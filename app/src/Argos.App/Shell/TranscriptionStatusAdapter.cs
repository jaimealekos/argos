using Argos.App.Audio;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.App.Shell;

/// <summary>Conecta el estado vivo de <see cref="TranscriptionQueue"/> con la franja de audio.</summary>
internal sealed class TranscriptionStatusAdapter : ITranscriptionStatus, IDisposable
{
    private readonly AppServices _services;
    private readonly TranscriptionQueue _queue;

    public TranscriptionStatusAdapter(AppServices services, TranscriptionQueue queue)
    {
        _services = services;
        _queue = queue;
        _queue.ProgressChanged += OnChanged;
        _queue.RecordingTranscribed += OnChanged;
    }

    public event EventHandler? Changed;

    public TranscriptionLiveState? LiveStateOf(long recordingId)
    {
        if (_queue.Current.CurrentRecordingId == recordingId)
            return TranscriptionLiveState.Running;

        CollectionSession? session = _services.Session;
        if (session is null)
            return null;

        lock (CatalogGate.Lock)
            return session.Db.Catalog.GetRecording(recordingId)?.TranscriptState == TranscriptState.Pending
                ? TranscriptionLiveState.Queued
                : null;
    }

    public int? PercentOf(long recordingId)
    {
        if (_queue.Current.CurrentRecordingId != recordingId || _queue.CurrentNoteFraction is not double fraction)
            return null;
        return (int)Math.Round(Math.Clamp(fraction, 0, 1) * 100);
    }

    public void Retry(long recordingId) => _queue.Retry(recordingId);

    public void Dispose()
    {
        _queue.ProgressChanged -= OnChanged;
        _queue.RecordingTranscribed -= OnChanged;
    }

    private void OnChanged(object? sender, TranscriptionProgress progress) => Changed?.Invoke(this, EventArgs.Empty);

    private void OnChanged(object? sender, long recordingId) => Changed?.Invoke(this, EventArgs.Empty);
}
