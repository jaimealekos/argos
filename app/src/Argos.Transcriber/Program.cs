using System.Text;
using Argos.Transcriber;
using Argos.Transcriber.Protocol;

string? modelPath = null;
string? vadPath = null;
for (var i = 0; i < args.Length - 1; i++)
{
    if (args[i] == "--model")
        modelPath = args[++i];
    else if (args[i] == "--vad")
        vadPath = args[++i];
}

if (string.IsNullOrWhiteSpace(modelPath) || string.IsNullOrWhiteSpace(vadPath))
{
    Console.Error.WriteLine("Uso: argos-transcriber --model <modelo.bin> --vad <silero.bin>");
    return 2;
}

Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

using var engine = new WhisperEngine(modelPath, vadPath);
var host = new TranscriberHost(engine);
host.Run();
return 0;

namespace Argos.Transcriber
{
    /// <summary>Bucle principal del transcriptor: lee peticiones y escribe respuestas por consola.</summary>
    internal sealed class TranscriberHost
    {
        private readonly WhisperEngine _engine;
        private readonly object _writeLock = new();
        private readonly object _currentLock = new();
        private CancellationTokenSource? _currentCancellation;
        private long? _currentId;
        private Task? _currentTask;

        public TranscriberHost(WhisperEngine engine) => _engine = engine;

        public void Run()
        {
            string? line;
            while ((line = Console.In.ReadLine()) is not null)
            {
                if (line.Length == 0)
                    continue;

                TranscriberRequest request;
                try
                {
                    request = TranscriberWireCodec.DecodeRequest(line);
                }
                catch (ProtocolException ex)
                {
                    Console.Error.WriteLine(ex.Message);
                    continue;
                }

                switch (request)
                {
                    case InfoRequest info:
                        HandleInfo(info);
                        break;
                    case TranscribeRequest transcribe:
                        StartTranscribe(transcribe);
                        break;
                    case CancelRequest cancel:
                        Cancel(cancel);
                        break;
                    case ShutdownRequest shutdown:
                        Write(new AckResponse(shutdown.Id));
                        StopCurrent();
                        return;
                    default:
                        Console.Error.WriteLine($"Petición no admitida: {TranscriberWireCodec.OpOf(request)}.");
                        break;
                }
            }

            StopCurrent();
        }

        private void HandleInfo(InfoRequest request)
        {
            try
            {
                AccelerationInfo acceleration = _engine.Load();
                Write(new InfoResponse(request.Id, _engine.ModelName, acceleration.Device));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Write(new ErrorResponse(request.Id, ex.Message));
            }
        }

        private void StartTranscribe(TranscribeRequest request)
        {
            var cancellation = new CancellationTokenSource();
            lock (_currentLock)
            {
                if (_currentTask is { IsCompleted: false })
                {
                    Write(new ErrorResponse(request.Id, "Ya hay una transcripción en curso."));
                    cancellation.Dispose();
                    return;
                }

                _currentCancellation = cancellation;
                _currentId = request.Id;
                _currentTask = Task.Run(() => TranscribeAsync(request, cancellation));
            }
        }

        private async Task TranscribeAsync(TranscribeRequest request, CancellationTokenSource cancellation)
        {
            try
            {
                float[] samples = AudioDecoder.ReadMono16k(request.Path);
                var progress = new InlineProgress(value => Write(new ProgressResponse(request.Id, value)));
                TranscriptionResult result = await _engine
                    .TranscribeAsync(samples, request.Language, progress, cancellation.Token)
                    .ConfigureAwait(false);

                Write(new TranscribedResponse(request.Id,
                    result.Segments.Select(segment => new WireTranscriptSegment(segment.StartMs, segment.EndMs, segment.Text))
                        .ToArray(),
                    result.NoSpeech));
            }
            catch (OperationCanceledException)
            {
                Write(new ErrorResponse(request.Id, "La transcripción se canceló."));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Write(new ErrorResponse(request.Id, ex.Message));
            }
            finally
            {
                lock (_currentLock)
                {
                    if (_currentId == request.Id)
                    {
                        _currentId = null;
                        _currentCancellation = null;
                        _currentTask = null;
                    }
                }

                cancellation.Dispose();
            }
        }

        private void Cancel(CancelRequest request)
        {
            lock (_currentLock)
            {
                if (_currentId == request.Target && _currentCancellation is not null)
                    _currentCancellation.Cancel();
            }

            Write(new AckResponse(request.Id));
        }

        private void StopCurrent()
        {
            lock (_currentLock)
            {
                if (_currentId is null)
                    return;
                _currentCancellation?.Cancel();
            }
        }

        private void Write(TranscriberResponse response)
        {
            string line = TranscriberWireCodec.EncodeResponse(response);
            lock (_writeLock)
            {
                Console.Out.WriteLine(line);
                Console.Out.Flush();
            }
        }

        private sealed class InlineProgress(Action<double> report) : IProgress<double>
        {
            public void Report(double value) => report(value);
        }
    }
}
