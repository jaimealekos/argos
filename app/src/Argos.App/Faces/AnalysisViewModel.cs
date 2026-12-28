using System.Diagnostics;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Analysis;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Faces;

/// <summary>
/// Panel de análisis: elige el ámbito (colección o carpeta) y las tareas (caras y contenido),
/// lanza el trabajo reanudable y muestra su progreso con pausa, continuación y cancelación.
/// El trabajo vive en <see cref="AppServices.CurrentJob"/>, así que sigue al cambiar de pestaña.
/// </summary>
public partial class AnalysisViewModel : ObservableObject
{
    private const string FacesTask = "faces";
    private const string IncompleteSetting = "faces.analysisIncomplete";

    private readonly AppServices _services;

    private CancellationTokenSource? _cts;
    private AnalysisJob? _hookedJob;
    private bool _attached;
    private string _scopeSummary = string.Empty;
    private string _deviceText = "Usando el procesador";
    private string? _errorMessage;
    private int _facesAnalyzed;
    private bool _facesPendingCluster;

    /// <summary>Crea el panel de análisis sobre una colección abierta.</summary>
    public AnalysisViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Attach();
        ShowInterruptedNotice();
        _ = RefreshScopeSummaryAsync();
    }

    /// <summary>Ámbito del análisis; null significa toda la colección.</summary>
    [ObservableProperty]
    private string? folderScope;

    /// <summary>Buscar y recortar caras.</summary>
    [ObservableProperty]
    private bool faces = true;

    /// <summary>Calcular la huella de contenido para buscar con palabras.</summary>
    [ObservableProperty]
    private bool content = true;

    /// <summary>Vuelve a analizar lo que ya estaba hecho.</summary>
    [ObservableProperty]
    private bool reprocess;

    /// <summary>«12.200 fotos · 3.400 ya analizadas».</summary>
    public string ScopeSummary => _scopeSummary;

    /// <summary>Estado del trabajo de análisis actual.</summary>
    public JobState State => _services.CurrentJob?.State ?? JobState.Idle;

    /// <summary>Última instantánea de progreso, o null si no hay análisis.</summary>
    public AnalysisProgress? Progress => _services.CurrentJob?.Progress;

    /// <summary>«1.240 de 8.800 · 315 caras nuevas · quedan 25 min», o null.</summary>
    public string? ProgressText
    {
        get
        {
            if (_services.CurrentJob is not { } job)
                return null;

            AnalysisProgress progress = job.Progress;
            var parts = new List<string>();
            if (progress.Total > 0)
                parts.Add(AnalysisProgressText.Count(progress));
            if (progress.FacesFound > 0)
                parts.Add(progress.FacesFound == 1
                    ? "1 cara nueva"
                    : $"{AnalysisProgressText.Number(progress.FacesFound)} caras nuevas");
            if (job.State is JobState.Running or JobState.Paused
                && AnalysisProgressText.Remaining(progress.Remaining) is { } remaining)
                parts.Add(remaining);

            return parts.Count == 0 ? null : string.Join(" · ", parts);
        }
    }

    /// <summary>«Usando la tarjeta gráfica (DirectML)» o «Usando el procesador».</summary>
    public string DeviceText => _deviceText;

    /// <summary>Hay un análisis en curso (para mostrar progreso y pausa).</summary>
    public bool IsActive => State is JobState.Running or JobState.Paused;

    /// <summary>El análisis está corriendo.</summary>
    public bool IsRunning => State == JobState.Running;

    /// <summary>El análisis está en pausa.</summary>
    public bool IsPaused => State == JobState.Paused;

    /// <summary>Mensaje del último fallo al empezar, o null si no hubo («Reintentar»).</summary>
    public string? ErrorMessage => _errorMessage;

    /// <summary>Hay un fallo que mostrar en el panel con un botón para reintentar.</summary>
    public bool HasError => !string.IsNullOrEmpty(_errorMessage);

    /// <summary>Vuelve a seguir el estado compartido del análisis.</summary>
    internal void Attach()
    {
        if (_attached)
            return;

        _attached = true;
        _services.CurrentJobChanged += OnCurrentJobChanged;
        HookJob();
    }

    /// <summary>Deja de seguir el estado compartido cuando la vista se descarta.</summary>
    internal void Detach()
    {
        if (!_attached)
            return;

        _attached = false;
        _services.CurrentJobChanged -= OnCurrentJobChanged;
        if (_hookedJob is not null)
        {
            _hookedJob.ProgressChanged -= OnJobProgress;
            _hookedJob = null;
        }
    }

    /// <summary>Lanza el análisis del ámbito y las tareas elegidos.</summary>
    [RelayCommand]
    private async Task StartAsync()
    {
        if (_services.Session is not { ReadOnly: false } session)
        {
            _services.Dialogs.ShowError("No se puede analizar",
                "Abre una colección en modo organizar para analizar las fotos.");
            return;
        }

        if (_services.CurrentJob is { State: JobState.Running or JobState.Paused })
            return;

        AnalysisTasks tasks = AnalysisTasks.None;
        if (Faces)
            tasks |= AnalysisTasks.Faces;
        if (Content)
            tasks |= AnalysisTasks.Content;
        if (tasks == AnalysisTasks.None)
        {
            _services.Dialogs.ShowError("No has elegido nada", "Marca al menos «Caras» o «Contenido».");
            return;
        }

        _facesAnalyzed = 0;
        _facesPendingCluster = false;
        SetError(null);
        _cts?.Dispose();
        _cts = new CancellationTokenSource();

        MarkInterrupted(true);

        var job = new AnalysisJob(session, _services.Engine, new AnalysisOptions { Reprocess = Reprocess });
        _services.CurrentJob = job;
        _ = UpdateDeviceTextAsync();

        string? scope = FolderScope;
        try
        {
            await job.RunAsync(scope, tasks, _cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            // Cancelar es normal: el análisis queda a medias y se puede continuar luego.
        }
        catch (EngineUnavailableException ex)
        {
            SetError($"El motor de reconocimiento no está disponible: {ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetError($"El análisis se ha detenido: {ex.Message}");
            _services.Dialogs.ShowError("El análisis se ha detenido", ex.Message);
        }
        finally
        {
            CancellationTokenSource? cts = _cts;
            _cts = null;
            cts?.Dispose();

            if (job.State == JobState.Completed)
                MarkInterrupted(false);

            if ((tasks & AnalysisTasks.Faces) != 0 && job.Progress.FacesFound > 0)
            {
                try
                {
                    await RunClusterAndSuggestAsync(scope).ConfigureAwait(true);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No puedo reagrupar las caras: {ex.Message}");
                }
            }

            if ((tasks & AnalysisTasks.Content) != 0)
            {
                try
                {
                    _services.SharedContentSearch?.Invalidate();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No puedo invalidar la búsqueda por contenido: {ex.Message}");
                }
            }

            await RefreshScopeSummaryAsync().ConfigureAwait(true);
            NotifyState();
            _services.RaiseFacesChanged();
            _services.RaiseAnalysisFinished();
        }
    }

    /// <summary>Pausa el análisis en curso; agrupa y sugiere si aparecieron caras nuevas.</summary>
    [RelayCommand]
    private void Pause()
    {
        if (_services.CurrentJob is not { } job)
            return;

        job.Pause();
        if (job.State == JobState.Paused && _facesPendingCluster && _services.Session is { } session)
        {
            _facesPendingCluster = false;
            _ = ClusterAfterPauseAsync(session, FolderScope);
        }

        NotifyState();
    }

    /// <summary>Reanuda un análisis en pausa.</summary>
    [RelayCommand]
    private void Resume()
    {
        _services.CurrentJob?.Resume();
        NotifyState();
    }

    /// <summary>Cancela el análisis en curso (es reanudable), sea manual o automático.</summary>
    [RelayCommand]
    private void Cancel()
    {
        if (_cts is not null)
            _cts.Cancel();
        else
            _services.CurrentJob?.RequestStop();
    }

    partial void OnFolderScopeChanged(string? value) => _ = RefreshScopeSummaryAsync();

    private async Task ClusterAfterPauseAsync(CollectionSession session, string? scope)
    {
        try
        {
            await RunClusterAndSuggestAsync(scope).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo reagrupar al pausar: {ex.Message}");
        }

        _services.RaiseFacesChanged();
        _services.RaiseAnalysisFinished();
    }

    private void OnCurrentJobChanged(object? sender, EventArgs e)
    {
        // Cerrar la colección deja el trabajo en null: se cancela sin preguntar porque es reanudable.
        // (AppServices ya avisa de CurrentJobChanged en el hilo de interfaz.)
        if (_services.CurrentJob is null)
            _cts?.Cancel();

        HookJob();
    }

    private void HookJob()
    {
        AnalysisJob? job = _services.CurrentJob;
        if (!ReferenceEquals(job, _hookedJob))
        {
            if (_hookedJob is not null)
                _hookedJob.ProgressChanged -= OnJobProgress;
            _hookedJob = job;
            if (job is not null)
                job.ProgressChanged += OnJobProgress;
        }

        NotifyState();
    }

    private void OnJobProgress(object? sender, AnalysisProgress progress)
    {
        // El progreso lo informa el hilo del análisis: la barra y los comandos se tocan en interfaz.
        _services.Post(() =>
        {
            if (progress.FacesFound > _facesAnalyzed)
            {
                _facesAnalyzed = progress.FacesFound;
                _facesPendingCluster = true;
            }

            NotifyState();
        });
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsPaused));
    }

    private Task RunClusterAndSuggestAsync(string? scope)
    {
        CollectionSession? session = _services.Session;
        return session is null
            ? Task.CompletedTask
            : new FaceAutoDetector(_services).RunClusterAndSuggestAsync(session, scope);
    }

    private async Task UpdateDeviceTextAsync()
    {
        try
        {
            EngineInfo info = await _services.Engine.GetInfoAsync().ConfigureAwait(true);
            _deviceText = info.Device.Contains("GPU", StringComparison.OrdinalIgnoreCase)
                || info.Device.Contains("DirectML", StringComparison.OrdinalIgnoreCase)
                ? "Usando la tarjeta gráfica (DirectML)"
                : "Usando el procesador";
            OnPropertyChanged(nameof(DeviceText));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Si el motor no está, el fallo se informa al intentar analizar.
        }
    }

    private void SetError(string? message)
    {
        _errorMessage = string.IsNullOrEmpty(message) ? null : message;
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
    }

    /// <summary>Marca si el análisis quedó a medias para avisar en la próxima apertura.</summary>
    private void MarkInterrupted(bool incomplete)
    {
        CollectionSession? session = _services.Session;
        if (session is null || session.ReadOnly)
            return;

        try
        {
            _services.TryWithDatabase(s => s.Db.Catalog.SetSetting(IncompleteSetting, incomplete ? "1" : null));
        }
        catch (ReadOnlyCatalogException)
        {
            // En solo lectura el aviso no persiste; no hay nada que reanudar.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo recordar el estado del análisis: {ex.Message}");
        }
    }

    private void ShowInterruptedNotice()
    {
        if (_services.AnalysisInterruptedNoticeShown || _services.CurrentJob is not null)
            return;

        CollectionSession? session = _services.Session;
        if (session is null || session.ReadOnly)
            return;

        string? flag;
        try
        {
            flag = _services.TryWithDatabase(s => s.Db.Catalog.GetSetting(IncompleteSetting));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer el estado del análisis: {ex.Message}");
            return;
        }

        if (flag != "1")
            return;

        _services.AnalysisInterruptedNoticeShown = true;
        _services.Dialogs.Toast(
            "El análisis quedó a medias. Puedes continuarlo desde Caras.",
            "Continuar",
            () => StartCommand.Execute(null));
    }

    private async Task RefreshScopeSummaryAsync()
    {
        if (_services.Session is not { } session)
            return;

        string? scope = FolderScope;
        try
        {
            (int total, int analyzed) = await Task.Run(() =>
                _services.TryWithDatabase(s => CountScope(s, scope))).ConfigureAwait(true);
            _scopeSummary = $"{Fotos(total)} · {Analizadas(analyzed)}";
            OnPropertyChanged(nameof(ScopeSummary));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo contar las fotos del ámbito: {ex.Message}");
        }
    }

    private static (int Total, int Analyzed) CountScope(CollectionSession session, string? scope)
    {
        IReadOnlyList<Photo> photos;
        if (string.IsNullOrWhiteSpace(scope))
        {
            photos = session.Db.Catalog.GetPhotos();
        }
        else
        {
            Folder? folder = session.Db.Catalog.GetFolder(RelPath.Normalize(scope));
            photos = folder is null
                ? Array.Empty<Photo>()
                : session.Db.Catalog.GetPhotosInFolder(folder.Id, recursive: true);
        }

        string? modelId = session.Db.Catalog.GetFaceAnalysisModel();
        if (modelId is null)
            return (photos.Count, 0);

        IReadOnlySet<long> analyzedIds = session.Db.Catalog.AnalyzedPhotoIds(FacesTask, modelId);
        int analyzed = 0;
        foreach (Photo photo in photos)
        {
            if (analyzedIds.Contains(photo.Id))
                analyzed++;
        }
        return (photos.Count, analyzed);
    }

    private static string Fotos(int count) =>
        count == 1 ? "1 foto" : $"{AnalysisProgressText.Number(count)} fotos";

    private static string Analizadas(int count) =>
        count == 1 ? "1 ya analizada" : $"{AnalysisProgressText.Number(count)} ya analizadas";
}
