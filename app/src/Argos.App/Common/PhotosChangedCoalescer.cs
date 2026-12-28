namespace Argos.App.Common;

/// <summary>
/// Agrupa avisos seguidos de <see cref="Argos.App.Shell.AppServices.PhotosChanged"/> en una sola recarga. Cada
/// aviso reinicia la espera; solo la última programación llega a ejecutar la acción. Lo usan las
/// pantallas que no están en la rejilla principal (Línea temporal, Mapa, Personas y ficha).
/// </summary>
internal sealed class PhotosChangedCoalescer : IDisposable
{
    /// <summary>Espera sin avisos nuevos antes de recargar.</summary>
    internal static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(150);

    private CancellationTokenSource? _pending;

    /// <summary>Espera antes de ejecutar la acción; configurable en pruebas.</summary>
    internal TimeSpan Delay { get; set; } = DefaultDelay;

    /// <summary>Espera inyectable en pruebas para controlar el agrupado.</summary>
    internal Func<TimeSpan, CancellationToken, Task> DelayHook { get; set; } = Task.Delay;

    /// <summary>Tarea de la última acción programada, para que las pruebas la esperen.</summary>
    internal Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>Programa la acción; si llega otro aviso antes, la anterior se descarta.</summary>
    internal void Schedule(Func<Task> action)
    {
        if (action is null)
            throw new ArgumentNullException(nameof(action));

        _pending?.Cancel();
        _pending?.Dispose();
        var cts = new CancellationTokenSource();
        _pending = cts;
        Pending = RunAsync(action, cts.Token);
    }

    /// <summary>Descarta lo programado y libera el token.</summary>
    internal void Cancel()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    /// <inheritdoc />
    public void Dispose() => Cancel();

    private async Task RunAsync(Func<Task> action, CancellationToken token)
    {
        try
        {
            await DelayHook(Delay, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (token.IsCancellationRequested)
            return;

        await action().ConfigureAwait(true);
    }
}
