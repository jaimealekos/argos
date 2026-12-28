using Argos.App.Common;

namespace Argos.App.Browser;

/// <summary>
/// Guarda en la caché local la pantalla de llegada de la colección (fotos de la rejilla y foto de
/// la vista previa) con un retardo que se reinicia con cada cambio, para que el precargador sepa
/// qué miniaturas adelantar la próxima vez. La escritura ocurre siempre fuera del hilo de interfaz.
/// </summary>
internal sealed class LandingRecorder : IDisposable
{
    /// <summary>Espera sin cambios antes de escribir: agrupa ráfagas de selección.</summary>
    internal static readonly TimeSpan DefaultSaveDelay = TimeSpan.FromSeconds(2);

    private readonly LocalCache _cache;
    private readonly string _collectionPath;
    private readonly TimeSpan _delay;
    private readonly object _sync = new();
    private readonly Timer _timer;
    private LandingSnapshot? _pending;
    private bool _disposed;

    /// <summary>Crea el registrador para una colección con el retardo indicado.</summary>
    public LandingRecorder(LocalCache cache, string collectionPath, TimeSpan delay)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _collectionPath = collectionPath ?? throw new ArgumentNullException(nameof(collectionPath));
        _delay = delay;
        _timer = new Timer(_ => Flush());
    }

    /// <summary>Anota el estado actual y reinicia la cuenta atrás; un estado sin fotos no se guarda.</summary>
    public void Schedule(LandingSnapshot snapshot)
    {
        if (snapshot is null)
            throw new ArgumentNullException(nameof(snapshot));
        if (snapshot.GridPhotoIds.Count == 0)
            return;

        lock (_sync)
        {
            if (_disposed)
                return;

            _pending = snapshot;
            _timer.Change(_delay, Timeout.InfiniteTimeSpan);
        }
    }

    /// <summary>Escribe ya lo pendiente, si hay algo. Lo llama el temporizador (hilo de fondo).</summary>
    internal void Flush()
    {
        LandingSnapshot? snapshot;
        lock (_sync)
        {
            snapshot = _pending;
            _pending = null;
        }

        if (snapshot is null)
            return;

        try
        {
            _cache.WriteLanding(_collectionPath, snapshot);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"No puedo guardar la pantalla de llegada de '{_collectionPath}': {ex.Message}");
        }
    }

    /// <summary>Para el temporizador y escribe en segundo plano lo que quedara pendiente.</summary>
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
                return;

            _disposed = true;
            _timer.Dispose();
        }

        _ = Task.Run(Flush);
    }
}
