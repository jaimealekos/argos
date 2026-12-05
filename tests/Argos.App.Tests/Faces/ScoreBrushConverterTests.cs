using Argos.App.Faces;
using Xunit;

namespace Argos.App.Tests.Faces;

public class ScoreBrushConverterTests
{
    [Theory]
    [InlineData(0.90, "Argos.Brush.Success")]
    [InlineData(0.89, "Argos.Brush.Accent")]
    [InlineData(0.70, "Argos.Brush.Accent")]
    [InlineData(0.69, "Argos.Brush.TextTertiary")]
    [InlineData(0.0, "Argos.Brush.TextTertiary")]
    public void BrushKey_UsesTheThreeSimilarityBands(double score, string expected) =>
        Assert.Equal(expected, ScoreBrushConverter.BrushKey(score));

    [Fact]
    public void BoardFaceItem_DescribesTheSimilarityWithItsSubject()
    {
        var item = new BoardFaceItem(faceId: 1, photoId: 2, score: 0.87, scoreSubject: "Carlos Lema");

        Assert.Equal("87\u00A0%", item.ScoreText);
        Assert.Equal("87\u00A0% de parecido con Carlos Lema", item.ScoreTooltip);
    }

    [Fact]
    public void BoardFaceItem_WithoutScore_HasNoTextOrTooltip()
    {
        var item = new BoardFaceItem(faceId: 1, photoId: 2, score: null, scoreSubject: null);

        Assert.Null(item.ScoreText);
        Assert.Null(item.ScoreTooltip);
    }
}
