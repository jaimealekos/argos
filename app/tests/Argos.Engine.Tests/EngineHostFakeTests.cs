using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Argos.Engine.Protocol;
using Xunit;

namespace Argos.Engine.Tests;

public class EngineHostFakeTests
{
    [Fact]
    public void ElMotorFalsoRespondeTodasLasOperaciones()
    {
        using var temp = new TempImages();
        using var engine = new FakeEngineClient();

        engine.Send(new InfoRequest(1));
        engine.Send(new FacesRequest(2, temp.Ana1, 1, 0));
        engine.Send(new EmbedFacesRequest(3, temp.Luis, 1, [new WireRect(0.4, 0.3, 0.2, 0.3)]));
        engine.Send(new ImageVectorRequest(4, temp.Playa, 1));
        engine.Send(new TextVectorRequest(5, "playa"));
        engine.Send(new ShutdownRequest(6));

        var responses = engine.Receive(6);

        var info = Assert.IsType<InfoResponse>(responses[1]);
        Assert.Equal("fake-faces", info.FaceModelId);
        Assert.Equal("fake-clip", info.ImageTextModelId);
        Assert.Equal("CPU", info.Device);
        Assert.Equal(WireCodec.ProtocolVersion, info.ProtocolVersion);

        var faces = Assert.IsType<FacesResponse>(responses[2]);
        var face = Assert.Single(faces.Faces);
        Assert.Equal(0.4, face.Rect.X, 6);
        Assert.Equal(0.3, face.Rect.Y, 6);
        Assert.Equal(0.2, face.Rect.W, 6);
        Assert.Equal(0.3, face.Rect.H, 6);
        Assert.Equal(0.99, face.Score, 6);
        Assert.Equal(512, face.Vector.Length);
        Assert.NotEmpty(face.Crop);

        var embedded = Assert.IsType<EmbedFacesResponse>(responses[3]);
        var item = Assert.Single(embedded.Items);
        Assert.NotNull(item.Vector);
        Assert.Equal(512, item.Vector!.Length);
        Assert.NotEmpty(item.Crop!);

        var imageVector = Assert.IsType<VectorResponse>(responses[4]);
        var textVector = Assert.IsType<VectorResponse>(responses[5]);
        Assert.Equal(512, imageVector.Vector.Length);
        Assert.Equal(512, textVector.Vector.Length);
        Assert.IsType<ShutdownResponse>(responses[6]);
    }

    [Fact]
    public void LosVectoresFalsosDerivanDelNombreDeFicheroYDelTexto()
    {
        using var temp = new TempImages();
        using var engine = new FakeEngineClient();

        engine.Send(new FacesRequest(1, temp.Ana1, 1, 0));
        engine.Send(new FacesRequest(2, temp.Ana2, 1, 0));
        engine.Send(new FacesRequest(3, temp.Luis, 1, 0));
        engine.Send(new ImageVectorRequest(4, temp.Playa, 1));
        engine.Send(new TextVectorRequest(5, "playa"));
        engine.Send(new ShutdownRequest(6));

        var responses = engine.Receive(6);

        var ana1 = ((FacesResponse)responses[1]).Faces[0].Vector;
        var ana2 = ((FacesResponse)responses[2]).Faces[0].Vector;
        var luis = ((FacesResponse)responses[3]).Faces[0].Vector;
        var playaImage = ((VectorResponse)responses[4]).Vector;
        var playaText = ((VectorResponse)responses[5]).Vector;

        Assert.Equal(ana1, ana2);
        Assert.NotEqual(ana1, luis);
        Assert.Equal(playaImage, playaText);
    }

    [Fact]
    public void RutaInexistenteDevuelveErrorYElProcesoSigueRespondiendo()
    {
        using var engine = new FakeEngineClient();

        engine.Send(new ImageVectorRequest(1, @"C:\no\existe\foto.jpg", 1));
        engine.Send(new InfoRequest(2));
        engine.Send(new ShutdownRequest(3));

        var responses = engine.Receive(3);

        var error = Assert.IsType<ErrorResponse>(responses[1]);
        Assert.Contains("No se pudo leer la imagen", error.Message);
        Assert.False(error.Ok);
        Assert.IsType<InfoResponse>(responses[2]);
        Assert.IsType<ShutdownResponse>(responses[3]);
    }

    private sealed class FakeEngineClient : IDisposable
    {
        private readonly Process _process;
        private readonly Dictionary<long, string> _ops = [];

        public FakeEngineClient()
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "argos-engine.exe");
            var startInfo = new ProcessStartInfo(exe, "--fake --threads 4")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            _process = Process.Start(startInfo) ?? throw new InvalidOperationException("No pude arrancar argos-engine.exe.");
            var ready = _process.StandardError.ReadLine();
            if (ready is null || !ready.Contains("listo", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"El motor no arrancó correctamente: {ready}");
            }
        }

        public void Send(EngineRequest request)
        {
            _ops[request.Id] = WireCodec.OpOf(request);
            _process.StandardInput.WriteLine(WireCodec.EncodeRequest(request));
            _process.StandardInput.Flush();
        }

        public Dictionary<long, EngineResponse> Receive(int count)
        {
            var responses = new Dictionary<long, EngineResponse>();
            for (var i = 0; i < count; i++)
            {
                var line = _process.StandardOutput.ReadLine()
                    ?? throw new InvalidOperationException("El motor cerró stdout antes de tiempo.");
                long id;
                using (var document = JsonDocument.Parse(line))
                {
                    id = document.RootElement.GetProperty("id").GetInt64();
                }

                responses[id] = WireCodec.DecodeResponse(line, _ops[id]);
            }

            return responses;
        }

        public void Dispose()
        {
            if (!_process.HasExited)
            {
                _process.StandardInput.Close();
                if (!_process.WaitForExit(5000))
                {
                    _process.Kill(entireProcessTree: true);
                }

                _process.WaitForExit();
            }

            _process.Dispose();
        }
    }

    private sealed class TempImages : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), $"argos-fake-{Guid.NewGuid():N}");

        public TempImages()
        {
            Directory.CreateDirectory(_directory);
            Ana1 = TestSupport.CreateJpeg(Path.Combine(_directory, "ana_1.jpg"), 64, 64);
            Ana2 = TestSupport.CreateJpeg(Path.Combine(_directory, "ana_2.jpg"), 64, 64);
            Luis = TestSupport.CreateJpeg(Path.Combine(_directory, "luis_1.jpg"), 64, 64);
            Playa = TestSupport.CreateJpeg(Path.Combine(_directory, "playa_3.jpg"), 64, 64);
        }

        public string Ana1 { get; }

        public string Ana2 { get; }

        public string Luis { get; }

        public string Playa { get; }

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }
}
