using System;
using Argos.Core.People;
using Xunit;

namespace Argos.Core.Tests.People;

/// <summary>Puntuación de calidad de retrato del selector «Cambiar retrato» (docs/DISENO.md §8.4).</summary>
public class PortraitScoreTests
{
    [Theory]
    [InlineData(0, 200)]
    [InlineData(200, 0)]
    [InlineData(-10, 200)]
    [InlineData(200, -10)]
    public void InvalidSizeScoresBelowSmallFaces(int width, int height)
    {
        double invalid = PortraitScore.Compute(width, height, 0.9);
        double tooSmall = PortraitScore.Compute(40, 40, 0.9);

        Assert.Equal(PortraitScore.InvalidScore, invalid);
        Assert.True(invalid < tooSmall, $"Una cara sin tamaño ({invalid}) debería quedar por debajo de una pequeña ({tooSmall}).");
    }

    [Fact]
    public void BiggerFaceScoresHigher()
    {
        double big = PortraitScore.Compute(300, 300, 0.5);
        double small = PortraitScore.Compute(100, 100, 0.5);

        Assert.True(big > small, $"La cara grande ({big}) debería superar a la pequeña ({small}).");
    }

    [Fact]
    public void FaceBelowMinimumSideGoesLast()
    {
        double validEnough = PortraitScore.Compute(81, 81, 0.0);
        double tooSmall = PortraitScore.Compute(79, 79, 1.0);

        Assert.True(tooSmall < 0, $"Una cara pequeña debería puntuar por debajo de cero, y dio {tooSmall}.");
        Assert.True(tooSmall < validEnough, "Una cara pequeña debería quedar por detrás de cualquier cara válida.");
    }

    [Fact]
    public void CustomMinimumSideMovesLargerFacesLast()
    {
        double withHighThreshold = PortraitScore.Compute(150, 150, 0.9, minimumSidePixels: 200);
        double normal = PortraitScore.Compute(150, 150, 0.9, minimumSidePixels: 100);

        Assert.True(withHighThreshold < 0);
        Assert.True(normal > withHighThreshold);
    }

    [Fact]
    public void DetectionScoreRaisesScore()
    {
        double confident = PortraitScore.Compute(200, 200, 0.95);
        double doubting = PortraitScore.Compute(200, 200, 0.10);

        Assert.True(confident > doubting);
    }

    [Fact]
    public void MissingDetectionScoreIsNeutral()
    {
        double missing = PortraitScore.Compute(200, 200, null);
        double neutral = PortraitScore.Compute(200, 200, 0.5);

        Assert.Equal(neutral, missing, precision: 10);
    }

    [Fact]
    public void ExtremeProportionScoresLowerThanSquare()
    {
        double square = PortraitScore.Compute(200, 200, 0.5);
        double elongated = PortraitScore.Compute(200, 900, 0.5);

        Assert.True(elongated < square, $"Una cara muy alargada ({elongated}) debería puntuar menos que una cuadrada ({square}).");
    }

    [Fact]
    public void NonPositiveMinimumSideThrows()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PortraitScore.Compute(200, 200, 0.5, minimumSidePixels: 0));
    }
}
