using Whisper.net;

namespace Argos.Transcriber.Speech;

/// <summary>Detector de voz basado en el modelo Silero de Whisper.net.</summary>
internal sealed class SileroVoiceActivityDetector : IDisposable
{
    private readonly string _modelPath;
    private readonly VadOptions _options;
    private WhisperVadFactory? _factory;
    private bool _disposed;

    public SileroVoiceActivityDetector(string modelPath, VadOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelPath);
        _modelPath = modelPath;
        _options = options;
    }

    public async Task<IReadOnlyList<SpeechSpan>> DetectAsync(float[] samples, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        var factory = GetFactory();
        WhisperVadProcessor processor;
        try
        {
            processor = factory.CreateBuilder()
                .WithThreshold(_options.Threshold)
                .WithMinSpeechDuration(_options.MinSpeech)
                .WithMinSilenceDuration(_options.MinSilence)
                .WithSpeechPadding(_options.SpeechPadding)
                .WithUseGpu(false)
                .Build();
        }
        catch (Exception ex)
        {
            throw new TranscriptionException(
                $"No se ha podido iniciar la detección de voz: {ex.Message} " +
                "Vuelve a instalar Argos para restaurar los modelos.", ex);
        }

        try
        {
            IReadOnlyList<VadSegmentData> segments =
                await processor.DetectSpeechAsync(samples, cancellationToken).ConfigureAwait(false);
            var spans = new List<SpeechSpan>(segments.Count);
            foreach (VadSegmentData segment in segments)
                spans.Add(new SpeechSpan(segment.Start, segment.End));
            return SpeechTimeline.Normalize(spans, AudioFormat.DurationOf(samples.Length));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new TranscriptionException(
                $"Ha fallado la detección de voz: {ex.Message} Vuelve a intentarlo.", ex);
        }
        finally
        {
            processor.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _factory?.Dispose();
    }

    private WhisperVadFactory GetFactory()
    {
        if (_factory is not null)
            return _factory;

        if (!File.Exists(_modelPath))
            throw new TranscriptionException(
                $"Falta el modelo de detección de voz «{_modelPath}». " +
                "Vuelve a instalar Argos para restaurar los modelos.");

        try
        {
            _factory = WhisperVadFactory.FromPath(_modelPath, new WhisperFactoryOptions { UseGpu = false });
            return _factory;
        }
        catch (Exception ex)
        {
            throw new TranscriptionException(
                $"No se ha podido cargar el modelo de detección de voz «{_modelPath}»: {ex.Message}", ex);
        }
    }

}
