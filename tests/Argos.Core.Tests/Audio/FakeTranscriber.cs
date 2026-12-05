using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Argos.Core.Audio;
using Argos.Core.Settings;
using Argos.Transcriber.Protocol;

namespace Argos.Core.Tests.Audio;

/// <summary>Proceso falso del transcriptor: habla el protocolo sin lanzar ningún ejecutable.</summary>
internal sealed class FakeTranscriberProcess : ITranscriberProcess
{
    private readonly BlockingLineReader _output = new();
    private readonly BlockingLineReader _error = new();
    private readonly RequestWriter _input;
    private readonly Func<FakeTranscriberProcess, TranscriberRequest, Task> _behavior;
    private volatile bool _exited;

    public FakeTranscriberProcess(Func<FakeTranscriberProcess, TranscriberRequest, Task> behavior)
    {
        _behavior = behavior;
        _input = new RequestWriter(this);
    }

    public bool HasExited => _exited;

    public TextWriter Input => _input;

    public TextReader Output => _output;

    public TextReader Error => _error;

    public void Send(TranscriberResponse response) =>
        _output.Enqueue(TranscriberWireCodec.EncodeResponse(response));

    public void Exit()
    {
        _exited = true;
        _output.Complete();
    }

    public void Kill() => Exit();

    public void Dispose() => Exit();

    internal void OnRequest(string line)
    {
        if (_exited)
            return;

        TranscriberRequest request;
        try
        {
            request = TranscriberWireCodec.DecodeRequest(line);
        }
        catch (ProtocolException)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _behavior(this, request).ConfigureAwait(false);
            }
            catch (Exception)
            {
                Exit();
            }
        });
    }

    private sealed class RequestWriter(FakeTranscriberProcess owner) : TextWriter
    {
        public override Encoding Encoding => new UTF8Encoding(false);

        public override void WriteLine(string? value)
        {
            if (value is not null)
                owner.OnRequest(value);
        }
    }

    private sealed class BlockingLineReader : TextReader
    {
        private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();

        public void Enqueue(string line) => _lines.Writer.TryWrite(line);

        public void Complete() => _lines.Writer.TryComplete();

        public override string? ReadLine()
        {
            if (_lines.Reader.TryRead(out string? line))
                return line;
            return _lines.Reader.Completion.IsCompleted ? null : null;
        }

        public override async Task<string?> ReadLineAsync()
        {
            try
            {
                if (!await _lines.Reader.WaitToReadAsync().ConfigureAwait(false))
                    return null;
                return await _lines.Reader.ReadAsync().ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }
    }
}

/// <summary>Comportamientos preparados para las pruebas de la cola.</summary>
internal static class FakeTranscriber
{
    public static Func<TranscriberSettings, ITranscriberProcess> Success(
        params (int StartMs, int EndMs, string Text)[] segments) =>
        _ => new FakeTranscriberProcess((process, request) =>
        {
            switch (request)
            {
                case InfoRequest info:
                    process.Send(new InfoResponse(info.Id, "ggml-large-v3", "CPU"));
                    break;
                case TranscribeRequest transcribe:
                    process.Send(new ProgressResponse(transcribe.Id, 0.5));
                    process.Send(new TranscribedResponse(transcribe.Id,
                        segments.Select(s => new WireTranscriptSegment(s.StartMs, s.EndMs, s.Text)).ToArray(),
                        NoSpeech: segments.Length == 0));
                    break;
                case CancelRequest cancel:
                    process.Send(new AckResponse(cancel.Id));
                    break;
                case ShutdownRequest shutdown:
                    process.Send(new AckResponse(shutdown.Id));
                    process.Exit();
                    break;
            }

            return Task.CompletedTask;
        });
}
