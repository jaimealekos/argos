namespace Argos.Core.Export;

/// <summary>Patrón del nombre de los JPG exportados.</summary>
public enum NamePattern
{
    /// <summary>Conserva el nombre original.</summary>
    Original,

    /// <summary>Antepone el nombre de la carpeta: `Carpeta_foto.jpg`.</summary>
    FolderAndName,

    /// <summary>Antepone la fecha de toma: `1989-08-11_foto.jpg`.</summary>
    DateAndName,
}

/// <summary>Opciones de la carpeta de JPG reducidos.</summary>
public sealed record JpegExportOptions(string TargetDir, int? MaxLongSide = 2048, int Quality = 90,
    NamePattern Names = NamePattern.FolderAndName, bool WriteXmp = false);

/// <summary>Progreso de una exportación: fotos hechas, total y la que se está tratando.</summary>
public sealed record ExportProgress(int Done, int Total, string? Current);

/// <summary>Resultado de una exportación.</summary>
public sealed record ExportResult(int Written, int Failed, IReadOnlyList<string> Errors, string TargetPath);

/// <summary>Opciones de la hoja de contactos en PDF (A4 vertical).</summary>
public sealed record ContactSheetOptions(string PdfPath, string Title, int Columns = 6, bool Captions = true);

/// <summary>Opciones del álbum en PDF (portada + una foto por página, A4 apaisado).</summary>
public sealed record AlbumOptions(string PdfPath, string Title, string? Subtitle,
    bool CaptionsWithPeople = true, bool IncludeNotes = true);

