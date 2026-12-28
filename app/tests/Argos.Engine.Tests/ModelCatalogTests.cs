using System.IO;
using Argos.Engine.Models;
using Xunit;

namespace Argos.Engine.Tests;

public class ModelCatalogTests
{
    [Fact]
    public void ManifiestoSinRegionInputSizeUsa640()
    {
        var manifest = ModelManifest.Parse("""{ "id": "scrfd-10g", "kind": "face-detector", "inputSize": 1280 }""");

        Assert.Equal(1280, manifest.InputSize);
        Assert.Equal(640, manifest.RegionInputSize);
    }

    [Fact]
    public void ManifiestoLeeRegionInputSize()
    {
        var manifest = ModelManifest.Parse("""{ "id": "scrfd-10g", "kind": "face-detector", "inputSize": 1280, "regionInputSize": 480 }""");

        Assert.Equal(480, manifest.RegionInputSize);
    }

    [Fact]
    public void ModeloOnnxCorruptoLanzaModelLoadExceptionConIdYRuta()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"argos-corrupt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(
                Path.Combine(directory, "active.json"),
                "{\"faceDetector\":\"corrupto\",\"faceEmbedder\":\"corrupto\",\"imageText\":null}");
            var modelDirectory = Path.Combine(directory, "corrupto");
            Directory.CreateDirectory(modelDirectory);
            File.WriteAllText(
                Path.Combine(modelDirectory, "manifest.json"),
                "{\"id\":\"corrupto\",\"kind\":\"face-detector\",\"file\":\"bad.onnx\",\"inputSize\":64," +
                "\"mean\":[127.5,127.5,127.5],\"std\":[128,128,128],\"channelOrder\":\"RGB\"," +
                "\"scoreThreshold\":0.5,\"nmsThreshold\":0.4}");
            File.WriteAllBytes(Path.Combine(modelDirectory, "bad.onnx"), [1, 2, 3, 4, 5, 6, 7, 8]);

            var exception = Assert.Throws<ModelLoadException>(() => ModelCatalog.Load(directory, preferDml: false));

            Assert.Contains("corrupto", exception.Message);
            Assert.Contains("bad.onnx", exception.Message);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
