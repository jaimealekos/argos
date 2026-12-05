using System;

namespace Argos.Core.Model;

/// <summary>Nombres en castellano de los valores de la interfaz.</summary>
public static class Labels
{
    /// <summary>Nombre visible de una etiqueta de color.</summary>
    public static string Name(ColorLabel c) => c switch
    {
        ColorLabel.None => "Sin color",
        ColorLabel.Red => "Rojo",
        ColorLabel.Orange => "Naranja",
        ColorLabel.Yellow => "Amarillo",
        ColorLabel.Green => "Verde",
        ColorLabel.Blue => "Azul",
        ColorLabel.Magenta => "Magenta",
        ColorLabel.Gray => "Gris",
        ColorLabel.Black => "Negro",
        ColorLabel.White => "Blanco",
        _ => throw new ArgumentOutOfRangeException(nameof(c), c,
            $"Etiqueta de color desconocida. Valores válidos: {string.Join(", ", Enum.GetNames(typeof(ColorLabel)))}."),
    };

    /// <summary>Nombre visible de la decisión del usuario sobre una foto.</summary>
    public static string Name(Pick p) => p switch
    {
        Pick.None => "Sin escoger",
        Pick.Rejected => "Rechazada",
        Pick.Pending => "Pendiente",
        Pick.Accepted => "Aceptada",
        _ => throw new ArgumentOutOfRangeException(nameof(p), p,
            $"Decisión desconocida. Valores válidos: {string.Join(", ", Enum.GetNames(typeof(Pick)))}."),
    };
}
