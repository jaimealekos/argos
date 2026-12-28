using Argos.Core.Model;
using Xunit;

namespace Argos.Core.Tests.Model;

public class LabelsTests
{
    [Theory]
    [InlineData(ColorLabel.None, "Sin color")]
    [InlineData(ColorLabel.Red, "Rojo")]
    [InlineData(ColorLabel.Orange, "Naranja")]
    [InlineData(ColorLabel.Yellow, "Amarillo")]
    [InlineData(ColorLabel.Green, "Verde")]
    [InlineData(ColorLabel.Blue, "Azul")]
    [InlineData(ColorLabel.Magenta, "Magenta")]
    [InlineData(ColorLabel.Gray, "Gris")]
    [InlineData(ColorLabel.Black, "Negro")]
    [InlineData(ColorLabel.White, "Blanco")]
    public void NameForColor(ColorLabel value, string expected)
    {
        Assert.Equal(expected, Labels.Name(value));
    }

    [Theory]
    [InlineData(Pick.None, "Sin escoger")]
    [InlineData(Pick.Rejected, "Rechazada")]
    [InlineData(Pick.Pending, "Pendiente")]
    [InlineData(Pick.Accepted, "Aceptada")]
    public void NameForPick(Pick value, string expected)
    {
        Assert.Equal(expected, Labels.Name(value));
    }
}
