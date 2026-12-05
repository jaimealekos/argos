using Argos.App.Common;
using Argos.Core.Model;
using Xunit;

namespace Argos.App.Tests.Common;

/// <summary>Lógica de los controles de etiquetado (docs/DISENO.md §7.10).</summary>
public class TaggingControlsTests
{
    [Theory]
    [InlineData(0, 3, 3)]
    [InlineData(3, 3, 0)]      // pulsar la estrella del valor actual quita la valoración
    [InlineData(5, 5, 0)]
    [InlineData(3, 7, 5)]      // se limita a 5
    [InlineData(3, -1, 0)]     // se limita a 0
    public void Stars_ToggleRating(int current, int clicked, int expected) =>
        Assert.Equal(expected, Stars.ToggleRating(current, clicked));

    [Theory]
    [InlineData(Pick.None, Pick.Accepted, Pick.Accepted)]
    [InlineData(Pick.Rejected, Pick.Rejected, Pick.None)] // pulsar el activo = sin escoger
    [InlineData(Pick.Pending, Pick.Accepted, Pick.Accepted)]
    public void Segmented_TogglePick(Pick current, Pick clicked, Pick expected) =>
        Assert.Equal(expected, Segmented.TogglePick(current, clicked));

    [Theory]
    [InlineData(ColorLabel.None, ColorLabel.Blue, ColorLabel.Blue)]
    [InlineData(ColorLabel.Red, ColorLabel.Red, ColorLabel.None)] // pulsar el activo = sin color
    [InlineData(ColorLabel.White, ColorLabel.Black, ColorLabel.Black)]
    public void ColorGrid_ToggleColor(ColorLabel current, ColorLabel clicked, ColorLabel expected) =>
        Assert.Equal(expected, ColorGrid.ToggleColor(current, clicked));
}
