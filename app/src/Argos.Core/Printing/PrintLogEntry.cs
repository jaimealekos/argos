namespace Argos.Core.Printing;

/// <summary>
/// Un trabajo entregado a la impresora. Los nombres del controlador (papel, tipo, calidad) son
/// nulos cuando su lista no tenía selección; un perfil nulo significa que el color lo gestiona el
/// controlador. <see cref="PhotoId"/> y <see cref="PhotoRelPath"/> sitúan la foto en la colección;
/// la ruta guardada es siempre relativa, nunca absoluta.
/// </summary>
public sealed record PrintLogEntry(
    DateTime When,
    long? PhotoId,
    string? PhotoRelPath,
    string SheetName,
    double SheetWidthCm, double SheetHeightCm,
    string? PaperSize,
    string? PaperType,
    string? Quality,
    int Dpi, int PixelWidth, int PixelHeight,
    double Enlargement,
    int Copies,
    bool Borderless,
    string Printer,
    string? Profile);

/// <summary>Una fila del registro con la colección a la que pertenece.</summary>
public sealed record PrintLogRow(string CollectionName, string CollectionRoot, PrintLogEntry Entry);

/// <summary>Resultado de leer el registro de todas las colecciones.</summary>
public sealed record PrintLogAllResult(
    IReadOnlyList<PrintLogRow> Rows,
    IReadOnlyList<string> UnavailableCollections);
