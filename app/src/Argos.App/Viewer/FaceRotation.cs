using Argos.Core.Model;

namespace Argos.App.Viewer;

/// <summary>
/// Rotación de rectángulos normalizados entre las coordenadas guardadas (imagen orientada por
/// EXIF, sin <c>user_rotation</c>) y las que muestra el visor (con la rotación de usuario).
/// </summary>
internal static class FaceRotation
{
    /// <summary>Rectángulo guardado a coordenadas de pantalla, aplicando la rotación de usuario.</summary>
    public static NormRect ForDisplay(NormRect rect, int userRotation) => Normalize(userRotation) switch
    {
        0 => rect,
        90 => new NormRect(1 - rect.Y - rect.H, rect.X, rect.H, rect.W),
        180 => new NormRect(1 - rect.X - rect.W, 1 - rect.Y - rect.H, rect.W, rect.H),
        _ => new NormRect(rect.Y, 1 - rect.X - rect.W, rect.H, rect.W),
    };

    /// <summary>Rectángulo de pantalla a coordenadas guardadas, deshaciendo la rotación de usuario.</summary>
    public static NormRect ForStorage(NormRect rect, int userRotation) =>
        ForDisplay(rect, (360 - Normalize(userRotation)) % 360);

    /// <summary>Normaliza a {0,90,180,270} y rechaza valores intermedios.</summary>
    private static int Normalize(int userRotation)
    {
        int normalized = ((userRotation % 360) + 360) % 360;
        if (normalized is not (0 or 90 or 180 or 270))
        {
            throw new ArgumentException(
                $"La rotación de usuario debe ser múltiplo de 90; se recibió {userRotation}.", nameof(userRotation));
        }

        return normalized;
    }
}
