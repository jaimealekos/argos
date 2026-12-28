using Argos.Engine.Faces;
using Xunit;

namespace Argos.Engine.Tests;

public class ScrfdDetectorTests
{
    private const int InputSize = 64;

    [Fact]
    public void DecodificaUnAnclaSinteticaConCajaYPuntos()
    {
        var outputs = SyntheticOutputs();
        var level0 = outputs[0];
        var boxes = outputs[3];
        var keypoints = outputs[6];

        // Rejilla de stride 8: celda (x=2, y=3), ancla 0.
        const int gridWidth = InputSize / 8;
        var index = (3 * gridWidth + 2) * 2;
        level0[index] = 0.9f;
        boxes[index * 4] = 0.5f;
        boxes[index * 4 + 1] = 0.5f;
        boxes[index * 4 + 2] = 0.5f;
        boxes[index * 4 + 3] = 0.5f;
        var expectedPoints = new float[] { 0.0f, 0.0f, 0.1f, 0.0f, 0.0f, 0.1f, -0.1f, 0.0f, 0.1f, 0.1f };
        for (var k = 0; k < 10; k++)
        {
            keypoints[index * 10 + k] = expectedPoints[k];
        }

        var faces = ScrfdDetector.DecodeOutputs(outputs, InputSize, 0.5f, 0.4f, scale: 1.0);

        var face = Assert.Single(faces);
        Assert.Equal(12f, face.X1, 3);
        Assert.Equal(20f, face.Y1, 3);
        Assert.Equal(20f, face.X2, 3);
        Assert.Equal(28f, face.Y2, 3);
        Assert.Equal(0.9f, face.Score, 3);
        Assert.Equal(16f, face.Landmarks[0], 3);
        Assert.Equal(24f, face.Landmarks[1], 3);
        Assert.Equal(16.8f, face.Landmarks[2], 3);
        Assert.Equal(24.8f, face.Landmarks[5], 3);
    }

    [Fact]
    public void NmsEliminaElDuplicadoConIouAlto()
    {
        var outputs = SyntheticOutputs();
        var scores = outputs[0];
        var boxes = outputs[3];

        const int gridWidth = InputSize / 8;
        var anchor0 = (3 * gridWidth + 2) * 2;
        var anchor1 = anchor0 + 1;

        // Dos cajas de 10 y 9 px centradas en el mismo punto: IoU ≈ 0.81.
        scores[anchor0] = 0.95f;
        SetBox(boxes, anchor0, 0.625f);
        scores[anchor1] = 0.90f;
        SetBox(boxes, anchor1, 0.5625f);

        var faces = ScrfdDetector.DecodeOutputs(outputs, InputSize, 0.5f, 0.4f, scale: 1.0);

        Assert.Single(faces);
        Assert.Equal(0.95f, faces[0].Score, 3);
    }

    [Fact]
    public void DeshaceElEscaladoDelLetterbox()
    {
        var outputs = SyntheticOutputs();
        const int gridWidth = InputSize / 8;
        var index = (3 * gridWidth + 2) * 2;
        outputs[0][index] = 0.9f;
        SetBox(outputs[3], index, 0.5f);

        var faces = ScrfdDetector.DecodeOutputs(outputs, InputSize, 0.5f, 0.4f, scale: 2.0);

        var face = Assert.Single(faces);
        Assert.Equal(6f, face.X1, 3);
        Assert.Equal(10f, face.Y1, 3);
        Assert.Equal(10f, face.X2, 3);
        Assert.Equal(14f, face.Y2, 3);
    }

    [Fact]
    public void ValidaLasFormasDeSalidaPorIndice()
    {
        Assert.True(ScrfdDetector.HasExpectedOutputShapes([1, 1, 1, 4, 4, 4, 10, 10, 10]));
        Assert.False(ScrfdDetector.HasExpectedOutputShapes([1, 1, 1, 4, 4, 4, 10, 10]));
        Assert.False(ScrfdDetector.HasExpectedOutputShapes([1, 1, 10, 4, 4, 4, 10, 10, 10]));
        Assert.False(ScrfdDetector.HasExpectedOutputShapes([1, 1, 1, 4, 4, 10, 10, 10, 10]));
    }

    private static float[][] SyntheticOutputs()
    {
        int[] counts = [(InputSize / 8) * (InputSize / 8) * 2, (InputSize / 16) * (InputSize / 16) * 2, (InputSize / 32) * (InputSize / 32) * 2];
        return
        [
            new float[counts[0]], new float[counts[1]], new float[counts[2]],
            new float[counts[0] * 4], new float[counts[1] * 4], new float[counts[2] * 4],
            new float[counts[0] * 10], new float[counts[1] * 10], new float[counts[2] * 10],
        ];
    }

    private static void SetBox(float[] boxes, int index, float half)
    {
        boxes[index * 4] = half;
        boxes[index * 4 + 1] = half;
        boxes[index * 4 + 2] = half;
        boxes[index * 4 + 3] = half;
    }
}
