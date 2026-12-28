using System;

namespace Argos.Core.Model;

/// <summary>Rectángulo normalizado [0,1] en la imagen orientada.</summary>
public readonly record struct NormRect(double X, double Y, double W, double H)
{
    /// <summary>Área del rectángulo.</summary>
    public double Area => W * H;

    /// <summary>Recorta los bordes al rango [0,1]; ancho y alto se reconstruyen como diferencia (mínimo 0).</summary>
    public NormRect Clamp()
    {
        double left = Math.Clamp(X, 0, 1);
        double top = Math.Clamp(Y, 0, 1);
        double right = Math.Clamp(X + W, 0, 1);
        double bottom = Math.Clamp(Y + H, 0, 1);
        return new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    /// <summary>Intersección sobre unión; devuelve 0 si la unión es 0.</summary>
    public double IoU(NormRect other)
    {
        double intersectionLeft = Math.Max(X, other.X);
        double intersectionTop = Math.Max(Y, other.Y);
        double intersectionRight = Math.Min(X + W, other.X + other.W);
        double intersectionBottom = Math.Min(Y + H, other.Y + other.H);

        double intersectionWidth = Math.Max(0, intersectionRight - intersectionLeft);
        double intersectionHeight = Math.Max(0, intersectionBottom - intersectionTop);
        double intersection = intersectionWidth * intersectionHeight;

        double union = Area + other.Area - intersection;
        return union <= 0 ? 0 : intersection / union;
    }

    /// <summary>Convierte un rectángulo en píxeles a coordenadas normalizadas.</summary>
    public static NormRect FromPixels(int x, int y, int w, int h, int imageWidth, int imageHeight)
    {
        if (imageWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(imageWidth), imageWidth, "El ancho de la imagen debe ser mayor que cero.");
        if (imageHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(imageHeight), imageHeight, "La altura de la imagen debe ser mayor que cero.");

        return new(
            (double)x / imageWidth,
            (double)y / imageHeight,
            (double)w / imageWidth,
            (double)h / imageHeight);
    }
}
