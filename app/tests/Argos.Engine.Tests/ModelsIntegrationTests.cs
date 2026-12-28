using System.IO;
using System.Text.Json;
using Argos.Engine.Clip;
using Argos.Engine.Faces;
using Argos.Engine.Imaging;
using Argos.Engine.Models;
using Xunit;

namespace Argos.Engine.Tests;

[Trait("Category", "Models")]
public class ModelsIntegrationTests
{
    private static readonly Lazy<MClipEmbedder?> ImageText = new(() =>
    {
        if (TestSupport.FindModelsDir() is not { } dir)
        {
            return null;
        }

        var manifest = ModelManifest.Load(Path.Combine(dir, "mclip-b32", "manifest.json"));
        return new MClipEmbedder(manifest, dir, new SessionFactory(preferDml: false));
    });

    private static readonly Lazy<ScrfdDetector?> Detector = new(() =>
    {
        if (TestSupport.FindModelsDir() is not { } dir)
        {
            return null;
        }

        var manifest = ModelManifest.Load(Path.Combine(dir, "scrfd-10g", "manifest.json"));
        return new ScrfdDetector(manifest, dir, new SessionFactory(preferDml: false));
    });

    [Fact]
    public void TokenizerCoincideConLaReferencia()
    {
        if (TestSupport.FindModelsDir() is not { } dir)
        {
            Assert.Skip("No hay carpeta models/ en la raíz del repositorio.");
            return;
        }

        var tokenizer = new WordPieceTokenizer(Path.Combine(dir, "mclip-b32", "tokenizer.json"));
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "reference.json")));
        foreach (var entry in document.RootElement.EnumerateObject())
        {
            if (!entry.Value.TryGetProperty("ids", out _))
            {
                continue;
            }

            var text = entry.Name;
            var expectedIds = entry.Value.GetProperty("ids").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            var expectedVector = entry.Value.GetProperty("vec_first8").EnumerateArray().Select(e => e.GetSingle()).ToArray();

            var ids = tokenizer.Encode(text);
            var vector = ImageText.Value!.EmbedText(text);

            Assert.Equal(expectedIds, ids);
            Assert.Equal(512, vector.Length);
            for (var i = 0; i < expectedVector.Length; i++)
            {
                Assert.Equal(expectedVector[i], vector[i], 1e-3);
            }
        }
    }

    [Fact]
    public void VectorDeImagenCoincideConLaReferencia()
    {
        if (TestSupport.FindModelsDir() is not { } dir)
        {
            Assert.Skip("No hay carpeta models/ en la raíz del repositorio.");
            return;
        }

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "reference.json")));
        var expected = document.RootElement.GetProperty("image:v0.jpg").GetProperty("vec")
            .EnumerateArray().Select(e => e.GetDouble()).ToArray();

        var image = EngineImage.Load(Path.Combine(dir, "reference-v0.jpg"), 1, 2048);
        var vector = ImageText.Value!.EmbedImage(image);

        Assert.Equal(expected.Length, vector.Length);
        double dot = 0, normExpected = 0, normActual = 0;
        for (var i = 0; i < expected.Length; i++)
        {
            dot += expected[i] * vector[i];
            normExpected += expected[i] * expected[i];
            normActual += (double)vector[i] * vector[i];
        }

        var cosine = dot / Math.Sqrt(normExpected * normActual);
        Assert.True(cosine >= 0.98, $"Coseno frente a la referencia de imagen: {cosine}.");
    }

    [Fact]
    public void TextoPlayaTiene512DimensionesYNormaUno()
    {
        if (ImageText.Value is null)
        {
            Assert.Skip("No hay carpeta models/ en la raíz del repositorio.");
            return;
        }

        var vector = ImageText.Value.EmbedText("playa");

        Assert.Equal(512, vector.Length);
        var norm = Math.Sqrt(vector.Sum(v => (double)v * v));
        Assert.Equal(1.0, norm, 1e-4);
    }

    [Fact]
    public void ImagenSinteticaSinCarasDaCeroCaras()
    {
        if (Detector.Value is null)
        {
            Assert.Skip("No hay carpeta models/ en la raíz del repositorio.");
            return;
        }

        var synthetic = new Bgr24Image(256, 256, new byte[256 * 256 * 3]);
        var faces = Detector.Value.Detect(synthetic);

        Assert.Empty(faces);
    }
}
