using System.Diagnostics;
using Argos.App.Shell;
using Argos.Core.Analysis;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Faces;
using Argos.Core.Storage;

namespace Argos.App.Faces;

/// <summary>
/// Busca en segundo plano las caras de las fotos que un escaneo acaba de añadir o cambiar y,
/// si aparecen caras nuevas, las agrupa y sugiere (tarea 111).
/// </summary>
public sealed class FaceAutoDetector
{
    private readonly AppServices _services;

    /// <summary>Crea el detector automático sobre el estado compartido de la aplicación.</summary>
    public FaceAutoDetector(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>Trabajo publicado como actual, o null si no se llegó a lanzar.</summary>
    internal AnalysisJob? Job { get; private set; }

    /// <summary>
    /// Analiza solo las caras de <paramref name="photoIds"/> y, al terminar, agrupa y sugiere si
    /// hubo caras nuevas. Deja el trabajo en <see cref="AppServices.CurrentJob"/> para que la
    /// pestaña Caras muestre el progreso y permita pausar y cancelar.
    /// </summary>
    public async Task RunAsync(CollectionSession session, IReadOnlyCollection<long> photoIds, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(photoIds);

        if (photoIds.Count == 0 || !_services.Settings.AutoDetectFaces)
            return;

        var job = new AnalysisJob(session, _services.Engine);
        if (!_services.TryBeginFaceJob(job))
        {
            Trace.TraceInformation("Ya hay un análisis en marcha; no se buscan las caras de las fotos nuevas.");
            return;
        }

        Job = job;
        try
        {
            await job.RunPhotosAsync(photoIds, AnalysisTasks.Faces, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cerrar la colección a media búsqueda es normal.
        }
        catch (EngineUnavailableException ex)
        {
            Trace.TraceWarning($"No puedo buscar las caras de las fotos nuevas: {ex.Message}");
            _services.Post(() => _services.Dialogs.Toast($"No se han podido buscar las caras: {ex.Message}"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"La búsqueda automática de caras falló: {ex.Message}");
            _services.Post(() => _services.Dialogs.Toast($"No se han podido buscar las caras: {ex.Message}"));
        }
        finally
        {
            if (job.State == JobState.Completed && job.Progress.FacesFound > 0)
            {
                try
                {
                    await RunClusterAndSuggestAsync(session, null).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No puedo reagrupar las caras nuevas: {ex.Message}");
                    _services.Post(() => _services.Dialogs.Toast($"No se han podido agrupar las caras: {ex.Message}"));
                }
            }

            _services.Post(() =>
            {
                _services.RaiseFacesChanged();
                _services.RaiseAnalysisFinished();
            });
        }
    }

    /// <summary>Agrupa y sugiere las caras sin confirmar de la colección o de una carpeta.</summary>
    public Task RunClusterAndSuggestAsync(CollectionSession session, string? scope)
    {
        ArgumentNullException.ThrowIfNull(session);
        return Task.Run(() =>
        {
            string? modelId;
            lock (CatalogGate.Lock)
                modelId = session.Db.Catalog.GetFaceAnalysisModel();

            if (modelId is null)
                return;

            lock (CatalogGate.Lock)
            {
                if (_services.IsClosing)
                    return;
                FaceRefresh.Run(session, modelId, scope);
            }
        });
    }
}
