namespace Argos.Core.Geo;

/// <summary>Proyección Web Mercator, la de las teselas del mapa.</summary>
public static class WebMercator
{
    /// <summary>Latitud máxima que cubre la proyección; por encima se recorta.</summary>
    public const double MaxLat = 85.05112878;

    /// <summary>Lado de una tesela en píxeles.</summary>
    public const int TileSize = 256;

    /// <summary>Coordenadas «mundo» en [0, 1) en x e y.</summary>
    public static (double X, double Y) ToWorld(double lat, double lon)
    {
        double clamped = Math.Clamp(lat, -MaxLat, MaxLat);
        double latitude = clamped * Math.PI / 180;

        double x = (lon + 180) / 360;
        x -= Math.Floor(x);

        double y = (1 - Math.Log(Math.Tan(latitude) + 1 / Math.Cos(latitude)) / Math.PI) / 2;
        return (x, y);
    }

    /// <summary>Latitud y longitud de una coordenada «mundo».</summary>
    public static (double Lat, double Lon) FromWorld(double x, double y)
    {
        x -= Math.Floor(x);
        double clampedY = Math.Clamp(y, 0, 1);

        double lon = x * 360 - 180;
        double n = Math.PI * (1 - 2 * clampedY);
        double lat = Math.Atan(Math.Sinh(n)) * 180 / Math.PI;
        return (lat, lon);
    }
}
