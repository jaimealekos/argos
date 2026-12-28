using System;
using System.Linq;
using Argos.Transcriber.Protocol;
using Xunit;

namespace Argos.Transcriber.Tests;

/// <summary>Protocolo de líneas JSON del transcriptor.</summary>
public class TranscriberProtocolTests
{
    [Fact]
    public void EveryRequestSurvivesTheRoundTrip()
    {
        TranscriberRequest[] requests =
        [
            new InfoRequest(1),
            new TranscribeRequest(2, @"C:\audio\nota.mp3", "es"),
            new CancelRequest(3, 2),
            new ShutdownRequest(4),
        ];

        foreach (TranscriberRequest request in requests)
        {
            string line = TranscriberWireCodec.EncodeRequest(request);
            Assert.DoesNotContain('\n', line);
            Assert.Equal(request, TranscriberWireCodec.DecodeRequest(line));
            Assert.Equal(TranscriberWireCodec.OpOf(request), TranscriberWireCodec.OpOf(
                TranscriberWireCodec.DecodeRequest(line)));
        }
    }

    [Fact]
    public void ProgressAndFinalResponsesAreDecoded()
    {
        var progress = (ProgressResponse)TranscriberWireCodec.DecodeResponse(
            "{\"id\":2,\"progress\":0.42}", "transcribe");
        Assert.Equal(0.42, progress.Progress, 3);

        var final = (TranscribedResponse)TranscriberWireCodec.DecodeResponse(
            "{\"id\":2,\"ok\":true,\"segments\":[{\"startMs\":0,\"endMs\":2300,\"text\":\"hola\"}],\"noSpeech\":false}",
            "transcribe");
        WireTranscriptSegment segment = Assert.Single(final.Segments);
        Assert.Equal(2300, segment.EndMs);
        Assert.Equal("hola", segment.Text);
        Assert.False(final.NoSpeech);
    }

    [Fact]
    public void ErrorsKeepTheirMessageWhateverTheOperation()
    {
        var error = (ErrorResponse)TranscriberWireCodec.DecodeResponse(
            "{\"id\":3,\"ok\":false,\"error\":\"falta el modelo\"}", "shutdown");
        Assert.Equal("falta el modelo", error.Message);
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("{\"id\":1}")]
    [InlineData("{\"id\":1,\"op\":\"desconocida\"}")]
    public void BrokenLinesThrowProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => TranscriberWireCodec.DecodeRequest(line));
    }

    [Fact]
    public void InfoResponseCarriesModelAndDevice()
    {
        var info = (InfoResponse)TranscriberWireCodec.DecodeResponse(
            "{\"id\":5,\"ok\":true,\"model\":\"ggml-large-v3-turbo-q8_0\",\"device\":\"Vulkan\"}", "info");
        Assert.Equal("Vulkan", info.Device);
    }
}
