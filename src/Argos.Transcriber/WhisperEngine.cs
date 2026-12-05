using Argos.Transcriber.Speech;
using Whisper.net;
using Whisper.net.Logger;

namespace Argos.Transcriber;

/// <summary>Segmento transcrito con tiempos en el audio original.</summary>
internal sealed record TranscribedSegment(int StartMs, int EndMs, string Text);

/// <summary>Resultado de una transcripción completa.</summary>
internal sealed record TranscriptionResult(IReadOnlyList<TranscribedSegment> Segments, bool NoSpeech);

/// <summary>Carga el modelo de Whisper y transcribe muestras de 16 kHz con recorte por voz.</summary>
internal sealed class WhisperEngine : IDisposable
{
    private const int BeamSize = 2;

    private readonly string _modelPath;
    private readonly string _vadModelPath;
    private readonly int _threads;
    private readonly object _loadLock = new();
    private WhisperFactory? _factory;
    private AccelerationInfo? _acceleration;
    private bool _disposed;

    public WhisperEngine(string modelPath, string vadModelPath)
    {
        _modelPath = modelPath;
        _vadModelPath = vadModelPath;
        _threads = Math.Max(1, Environment.ProcessorCount - 1);
    }

    /// <summary>Nombre del modelo sin extensión, como lo publica el protocolo.</summary>
    public string ModelName => Path.GetFileNameWithoutExtension(_modelPath);

    /// <summary>Carga el modelo si aún no está cargado y devuelve la aceleración detectada.</summary>
    public AccelerationInfo Load()
    {
        lock (_loadLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_acceleration is not null)
                return _acceleration;

            if (!File.Exists(_modelPath))
                throw MissingModel();

            var messages = new List<string>();
            WhisperFactory? factory = null;
            using (LogProvider.AddLogger((_, message) =>
            {
                if (message is not null)
                {
                    lock (messages)
                        messages.Add(message);
                }
            }))
            {
                try
                {
                    factory = WhisperFactory.FromPath(
                        _modelPath, new WhisperFactoryOptions { UseGpu = true });

                    // FromPath no lanza si falla la carga: el error real sale al crear el builder.
                    using WhisperProcessor processor = factory.CreateBuilder().Build();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    factory?.Dispose();
                    throw new TranscriptionException(
                        $"No se ha podido cargar el modelo de transcripción «{Path.GetFileName(_modelPath)}»: " +
                        $"{ex.Message} Vuelve a instalar Argos.", ex);
                }
            }

            AccelerationInfo acceleration;
            lock (messages)
                acceleration = WhisperLogParser.Parse(messages, _threads);

            _factory = factory;
            _acceleration = acceleration;
            return acceleration;
        }
    }

    /// <summary>Transcribe las muestras ya decodificadas a 16 kHz mono.</summary>
    public async Task<TranscriptionResult> TranscribeAsync(
        float[] samples, string language, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        ObjectDisposedException.ThrowIf(_disposed, this);

        Load();
        WhisperFactory factory = _factory
            ?? throw new TranscriptionException("El modelo de transcripción no está cargado.");

        if (samples.Length == 0)
            return new TranscriptionResult([], NoSpeech: true);

        var vad = new SileroVoiceActivityDetector(_vadModelPath, VadOptions.Default);
        IReadOnlyList<SpeechSpan> spans;
        try
        {
            spans = await vad.DetectAsync(samples, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            vad.Dispose();
        }

        if (spans.Count == 0)
            return new TranscriptionResult([], NoSpeech: true);

        SpeechTimeline timeline = SpeechTimeline.Build(samples, spans);
        if (timeline.Samples.Length == 0)
            return new TranscriptionResult([], NoSpeech: true);

        using WhisperProcessor processor = factory.CreateBuilder()
            .WithLanguage(language)
            .WithBeamSearchSamplingStrategy(builder => builder.WithBeamSize(BeamSize))
            .WithThreads(_threads)
            .WithProgressHandler(value => progress?.Report(value / 100.0))
            .Build();

        var segments = new List<TranscribedSegment>();
        await foreach (SegmentData segment in processor
                           .ProcessAsync(timeline.Samples, cancellationToken).ConfigureAwait(false))
        {
            string text = segment.Text.Trim();
            if (text.Length == 0)
                continue;

            TimeSpan start = timeline.ToOriginal(segment.Start);
            TimeSpan end = timeline.ToOriginal(segment.End);
            segments.Add(new TranscribedSegment(
                (int)Math.Round(start.TotalMilliseconds),
                (int)Math.Round(end.TotalMilliseconds),
                text));
        }

        return new TranscriptionResult(segments, segments.Count == 0);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _factory?.Dispose();
    }

    private TranscriptionException MissingModel() =>
        new($"Falta el modelo de transcripción «{_modelPath}». Vuelve a instalar Argos.");
}
