namespace Argos.Core.Geo;

/// <summary>Foto con coordenadas para el mapa.</summary>
/// <param name="PhotoId">Identificador de la foto.</param>
/// <param name="Lat">Latitud WGS84 en grados.</param>
/// <param name="Lon">Longitud WGS84 en grados.</param>
/// <param name="Rank">
/// Prioridad para elegir la foto que representa un grupo (mayor = mejor): estrellas, luego
/// escoger (aceptada &gt; pendiente &gt; sin escoger &gt; rechazada) y, por último, la fecha más
/// reciente. Sin saturación.
/// </param>
public readonly record struct GeoPoint(long PhotoId, double Lat, double Lon, long Rank);
