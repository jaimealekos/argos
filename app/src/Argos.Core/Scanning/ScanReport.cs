namespace Argos.Core.Scanning;

/// <summary>Avance de un escaneo: ficheros vistos y procesados y carpeta actual.</summary>
public sealed record ScanProgress(int FilesSeen, int FilesProcessed, string? CurrentFolder);

/// <summary>Resultado de un escaneo de la colección.</summary>
public sealed record ScanReport(int Added, int Updated, int Moved, int MarkedMissing, int Unchanged, int Failed,
    IReadOnlyList<string> Errors, TimeSpan Elapsed);
