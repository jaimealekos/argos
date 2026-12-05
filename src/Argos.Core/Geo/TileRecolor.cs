namespace Argos.Core.Geo;

/// <summary>Recoloreado que se aplica a las teselas de un origen al decodificarlas.</summary>
public enum TileRecolor
{
    /// <summary>Sin recolorear: los colores de la tesela se conservan.</summary>
    None,

    /// <summary>Gris oscuro con la curva del tema oscuro (fondo ≈ 72, textos claros).</summary>
    DarkCanvas,

    /// <summary>Gris claro con contraste suave (fondo ≈ 232, textos ≈ 110).</summary>
    LightCanvas,
}

/// <summary>
/// Recolorea píxeles BGRA a gris con la curva de cada tema (tarea 73). El origen de detalle es
/// World Street Map, de colores claros; estas curvas lo acercan a los Canvas oscuro y claro.
/// </summary>
public static class TileRecolorizer
{
    private const int BytesPerPixel = 4;
    private const double RedWeight = 0.299;
    private const double GreenWeight = 0.587;
    private const double BlueWeight = 0.114;

    // Curva oscura: fondo 237 → 72, carreteras 255 → ≈ 86, textos 93 → ≈ 167.
    private const double DarkBackgroundInput = 237;
    private const double DarkBackgroundOutput = 72;
    private const double DarkThreshold = 200;
    private const double DarkShadowBase = 44;
    private const double DarkShadowSlope = 1.15;
    private const double DarkHighlightSlope = 0.75;

    // Curva clara: recta entre el texto (93 → 110) y el fondo (237 → 232).
    private const double LightTextInput = 93;
    private const double LightTextOutput = 110;
    private const double LightBackgroundInput = 237;
    private const double LightBackgroundOutput = 232;
    private const double LightSlope =
        (LightBackgroundOutput - LightTextOutput) / (LightBackgroundInput - LightTextInput);

    /// <summary>
    /// Aplica <paramref name="recolor"/> a un búfer BGRA. No toca el alfa y no hace nada si el modo
    /// es <see cref="TileRecolor.None"/>.
    /// </summary>
    /// <exception cref="ArgumentException">Si el búfer no es un múltiplo de 4 bytes.</exception>
    public static void Apply(Span<byte> pixels, TileRecolor recolor)
    {
        if (recolor == TileRecolor.None)
            return;
        if (recolor is not (TileRecolor.DarkCanvas or TileRecolor.LightCanvas))
        {
            throw new ArgumentOutOfRangeException(nameof(recolor), recolor,
                "Recoloreado desconocido: solo se admite None, DarkCanvas o LightCanvas.");
        }

        if (pixels.Length % BytesPerPixel != 0)
            throw new ArgumentException("Los píxeles BGRA deben ocupar un múltiplo de 4 bytes.", nameof(pixels));

        for (int index = 0; index < pixels.Length; index += BytesPerPixel)
        {
            double luminance = pixels[index + 2] * RedWeight
                + pixels[index + 1] * GreenWeight
                + pixels[index] * BlueWeight;
            byte value = recolor switch
            {
                TileRecolor.DarkCanvas => DarkValue(luminance),
                TileRecolor.LightCanvas => LightValue(luminance),
                _ => throw new ArgumentOutOfRangeException(nameof(recolor), recolor,
                    "Recoloreado desconocido: solo se admite None, DarkCanvas o LightCanvas."),
            };

            pixels[index] = value;
            pixels[index + 1] = value;
            pixels[index + 2] = value;
        }
    }

    private static byte DarkValue(double value)
    {
        double mapped = value >= DarkThreshold
            ? DarkBackgroundOutput + (value - DarkBackgroundInput) * DarkHighlightSlope
            : DarkShadowBase + (DarkThreshold - value) * DarkShadowSlope;
        return (byte)Math.Clamp(Math.Round(mapped), 0, 255);
    }

    private static byte LightValue(double value)
    {
        double mapped = LightTextOutput + (value - LightTextInput) * LightSlope;
        return (byte)Math.Clamp(Math.Round(mapped), 0, 255);
    }
}
