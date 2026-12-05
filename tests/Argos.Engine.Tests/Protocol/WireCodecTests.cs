using Argos.Engine.Protocol;
using Xunit;

namespace Argos.Engine.Tests.Protocol;

public class WireCodecTests
{
    [Fact]
    public void RequestsPreserveAllFieldsOnRoundTrip()
    {
        EngineRequest[] requests =
        [
            new InfoRequest(1),
            new FacesRequest(2, @"C:\imgs\a.jpg", 6, 40),
            new EmbedFacesRequest(3, @"C:\imgs\b.jpg", 1,
            [
                new WireRect(0.1, 0.2, 0.3, 0.4),
                new WireRect(0, 0, 1, 1),
            ]),
            new ImageVectorRequest(4, @"C:\imgs\c.jpg", 8),
            new TextVectorRequest(5, "hola mundo"),
            new ShutdownRequest(6),
        ];

        foreach (var request in requests)
        {
            var line = WireCodec.EncodeRequest(request);
            var decoded = WireCodec.DecodeRequest(line);
            Assert.Equal(WireCodec.OpOf(request), WireCodec.OpOf(decoded));
            Assert.Equivalent(request, decoded, strict: true);
        }
    }

    [Fact]
    public void ResponsesPreserveAllFieldsOnRoundTrip()
    {
        EngineResponse[] responses =
        [
            new InfoResponse(1, "model-face", "model-text", "DirectML", WireCodec.ProtocolVersion),
            new InfoResponse(2, "model-face", null, "CPU", WireCodec.ProtocolVersion),
            new FacesResponse(3,
            [
                new DetectedFace(
                    new WireRect(0.1, 0.2, 0.3, 0.4),
                    0.98,
                    [0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0],
                    [1.5f, -2.0f, 3.25f],
                    [0x01, 0x02, 0x03]),
            ]),
            new EmbedFacesResponse(4,
            [
                new EmbeddedFace([0.5f, 0.25f], [0x09, 0x08]),
                new EmbeddedFace(null, null),
            ]),
            new VectorResponse(5, [1f, -2f, 3.5f]),
            new VectorResponse(6, []),
            new ShutdownResponse(7),
            new ErrorResponse(8, "sin modelo"),
        ];

        foreach (var response in responses)
        {
            var line = WireCodec.EncodeResponse(response);
            var decoded = WireCodec.DecodeResponse(line, OpFor(response));
            Assert.Equivalent(response, decoded, strict: true);
        }
    }

    [Fact]
    public void EncodeRequestHasNoNewlines()
    {
        EngineRequest[] requests =
        [
            new InfoRequest(1),
            new FacesRequest(2, @"C:\imgs\a.jpg", 6, 40),
            new EmbedFacesRequest(3, @"C:\imgs\b.jpg", 1, [new WireRect(0, 0, 1, 1)]),
            new ImageVectorRequest(4, @"C:\imgs\c.jpg", 8),
            new TextVectorRequest(5, "con\nsalto"),
            new ShutdownRequest(6),
        ];

        foreach (var request in requests)
        {
            var line = WireCodec.EncodeRequest(request);
            Assert.DoesNotContain('\n', line);
            Assert.DoesNotContain('\r', line);
        }
    }

    [Theory]
    [InlineData("info")]
    [InlineData("faces")]
    [InlineData("embedFaces")]
    [InlineData("imageVector")]
    [InlineData("textVector")]
    [InlineData("shutdown")]
    [InlineData("desconocida")]
    public void ErrorResponseDecodesForAnyOp(string op)
    {
        var response = WireCodec.DecodeResponse("{\"id\":3,\"ok\":false,\"error\":\"x\"}", op);

        var error = Assert.IsType<ErrorResponse>(response);
        Assert.Equal(3, error.Id);
        Assert.Equal("x", error.Message);
        Assert.False(error.Ok);
    }

    [Fact]
    public void InfoJsonContainsNullImageTextModelId()
    {
        var line = WireCodec.EncodeResponse(new InfoResponse(1, "m", null, "CPU", WireCodec.ProtocolVersion));

        Assert.Contains("\"imageTextModelId\":null", line);
    }

    [Fact]
    public void OkResponseDoesNotEmitErrorKey()
    {
        var line = WireCodec.EncodeResponse(new InfoResponse(1, "m", null, "CPU", WireCodec.ProtocolVersion));

        Assert.DoesNotContain("\"error\"", line);
    }

    [Fact]
    public void InfoImageTextModelIdWrongTypeThrowsProtocolException()
    {
        var line = "{\"id\":1,\"ok\":true,\"faceModelId\":\"f\",\"imageTextModelId\":5,\"device\":\"CPU\",\"protocolVersion\":1}";

        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse(line, "info"));
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("{}")]
    [InlineData("{\"op\":\"info\"}")]
    [InlineData("{\"id\":1}")]
    [InlineData("{\"id\":1,\"op\":\"desconocida\"}")]
    [InlineData("[1,2,3]")]
    public void InvalidRequestLineThrowsProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeRequest(line));
    }

    [Theory]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"orientation\":1,\"minFacePx\":20}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":5,\"orientation\":1,\"minFacePx\":20}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":\"p\",\"minFacePx\":20}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":\"p\",\"orientation\":\"x\",\"minFacePx\":20}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":\"p\",\"orientation\":0,\"minFacePx\":20}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":\"p\",\"orientation\":9,\"minFacePx\":20}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":\"p\",\"orientation\":1}")]
    [InlineData("{\"id\":1,\"op\":\"faces\",\"path\":\"p\",\"orientation\":1,\"minFacePx\":\"x\"}")]
    [InlineData("{\"id\":1,\"op\":\"embedFaces\",\"path\":\"p\",\"orientation\":1}")]
    [InlineData("{\"id\":1,\"op\":\"embedFaces\",\"path\":\"p\",\"orientation\":1,\"rects\":{}}")]
    [InlineData("{\"id\":1,\"op\":\"embedFaces\",\"path\":\"p\",\"orientation\":9,\"rects\":[]}")]
    [InlineData("{\"id\":1,\"op\":\"imageVector\",\"orientation\":1}")]
    [InlineData("{\"id\":1,\"op\":\"imageVector\",\"path\":\"p\"}")]
    [InlineData("{\"id\":1,\"op\":\"imageVector\",\"path\":\"p\",\"orientation\":9}")]
    [InlineData("{\"id\":1,\"op\":\"textVector\"}")]
    [InlineData("{\"id\":1,\"op\":\"textVector\",\"text\":5}")]
    public void MissingOrMistypedRequestFieldsThrowProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeRequest(line));
    }

    [Theory]
    [InlineData("no es json")]
    [InlineData("{\"id\":1}")]
    [InlineData("{\"ok\":true}")]
    public void InvalidResponseLineThrowsProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse(line, "info"));
    }

    [Theory]
    [InlineData("{\"id\":0,\"op\":\"info\"}")]
    [InlineData("{\"id\":-5,\"op\":\"info\"}")]
    public void NonPositiveRequestIdThrowsProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeRequest(line));
    }

    [Fact]
    public void NonPositiveResponseIdThrowsProtocolException()
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse("{\"id\":0,\"ok\":true}", "info"));
    }

    [Fact]
    public void ErrorResponseWithoutErrorThrowsProtocolException()
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse("{\"id\":3,\"ok\":false}", "info"));
    }

    [Theory]
    [InlineData("{\"id\":1,\"op\":\"embedFaces\",\"path\":\"p\",\"orientation\":1,\"rects\":[1]}")]
    [InlineData("{\"id\":1,\"op\":\"embedFaces\",\"path\":\"p\",\"orientation\":1,\"rects\":[{\"x\":0}]}")]
    public void MalformedRectsThrowProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeRequest(line));
    }

    [Theory]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":1,\"score\":0.5,\"landmarks\":[],\"vector\":\"\",\"crop\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"landmarks\":[0,0,0,0,0,0,0,0,0,0],\"vector\":\"\",\"crop\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"vector\":\"\",\"crop\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"landmarks\":[0,0,0,0,0,0,0,0,0,0],\"crop\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"landmarks\":[0,0,0,0,0,0,0,0,0,0],\"vector\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"landmarks\":[\"x\"],\"vector\":\"\",\"crop\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"landmarks\":[0,0,0,0,0,0,0,0,0,0],\"vector\":5,\"crop\":\"\"}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"landmarks\":[0,0,0,0,0,0,0,0,0,0],\"vector\":\"\",\"crop\":5}]}")]
    public void MalformedFacesThrowProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse(line, "faces"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[0,0,0,0,0,0,0,0,0]")]
    [InlineData("[0,0,0,0,0,0,0,0,0,0,0]")]
    public void LandmarksMustHaveTenNumbers(string landmarks)
    {
        var line = "{\"id\":1,\"ok\":true,\"faces\":[{\"rect\":{\"x\":0,\"y\":0,\"w\":1,\"h\":1},\"score\":0.5,\"landmarks\":" + landmarks + ",\"vector\":\"\",\"crop\":\"\"}]}";

        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse(line, "faces"));
    }

    [Theory]
    [InlineData("{\"id\":1,\"ok\":true,\"vector\":\"!!!\"}")]
    [InlineData("{\"id\":1,\"ok\":true}")]
    public void InvalidVectorResponseThrowsProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse(line, "imageVector"));
    }

    [Theory]
    [InlineData("{\"id\":1,\"ok\":true,\"items\":[{\"vector\":\"!!!\",\"crop\":null}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"items\":[{\"crop\":null}]}")]
    [InlineData("{\"id\":1,\"ok\":true,\"items\":[{\"vector\":null}]}")]
    public void MalformedEmbeddedFacesThrowProtocolException(string line)
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeResponse(line, "embedFaces"));
    }

    [Fact]
    public void InvalidBase64VectorThrowsProtocolException()
    {
        Assert.Throws<ProtocolException>(() => WireCodec.DecodeVector("!!!"));
    }

    [Fact]
    public void VectorLengthNotMultipleOfFourThrowsProtocolException()
    {
        var b64 = Convert.ToBase64String([1, 2, 3]);

        Assert.Throws<ProtocolException>(() => WireCodec.DecodeVector(b64));
    }

    [Fact]
    public void ErrorMessageIncludesReasonAndLine()
    {
        var ex = Assert.Throws<ProtocolException>(() => WireCodec.DecodeRequest("basura"));
        Assert.Contains("Mensaje del motor no válido", ex.Message);
        Assert.Contains("basura", ex.Message);
    }

    [Fact]
    public void ErrorMessageTruncatesLineTo200Characters()
    {
        var line = new string('y', 300);

        var ex = Assert.Throws<ProtocolException>(() => WireCodec.DecodeRequest(line));

        Assert.Contains(new string('y', 200), ex.Message);
        Assert.DoesNotContain(new string('y', 201), ex.Message);
        Assert.EndsWith(new string('y', 200), ex.Message);
    }

    [Fact]
    public void VectorPreservesBitsOnRoundTrip()
    {
        float[] vector = [0f, 1f, -1.5f, float.Epsilon, float.MaxValue, float.MinValue, float.NaN, float.PositiveInfinity];

        var decoded = WireCodec.DecodeVector(WireCodec.EncodeVector(vector));

        AssertBitsEqual(vector, decoded);
    }

    [Fact]
    public void EmptyVectorPreservesBitsOnRoundTrip()
    {
        AssertBitsEqual([], WireCodec.DecodeVector(WireCodec.EncodeVector([])));
    }

    private static string OpFor(EngineResponse response) => response switch
    {
        InfoResponse => "info",
        FacesResponse => "faces",
        EmbedFacesResponse => "embedFaces",
        VectorResponse => "imageVector",
        ShutdownResponse => "shutdown",
        _ => "info",
    };

    private static void AssertBitsEqual(float[] expected, float[] actual)
    {
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.Equal(
                BitConverter.SingleToInt32Bits(expected[i]),
                BitConverter.SingleToInt32Bits(actual[i]));
        }
    }
}
