using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using Argos.Core.Collections;
using Argos.Core.Model;
using PdfSharp.Fonts;

namespace Argos.Core.Export;

/// <summary>Apoyo interno compartido por las exportaciones.</summary>
internal static class ExportSupport
{
    private static readonly object FontLock = new();
    private static bool _pdfFontsReady;

    /// <summary>Lado largo máximo de la imagen del álbum.</summary>
    public const int AlbumMaxLongSide = 2048;

    /// <summary>Calidad JPEG de la imagen del álbum.</summary>
    public const int AlbumJpegQuality = 88;

    /// <summary>Codificación UTF-8 sin marca de orden de bytes.</summary>
    public static readonly System.Text.UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Registra una única vez el resolutor de fuentes de Windows de PDFsharp (build Core).
    /// Sin él, PDFsharp 6 no sabe dibujar texto con fuentes del sistema.
    /// </summary>
    public static void EnsurePdfFonts()
    {
        if (_pdfFontsReady)
            return;

        lock (FontLock)
        {
            if (_pdfFontsReady)
                return;
            GlobalFontSettings.UseWindowsFontsUnderWindows = true;
            _pdfFontsReady = true;
        }
    }

    /// <summary>Codifica un mapa de bits como JPEG con la calidad indicada y sin metadatos.</summary>
    public static byte[] EncodeJpeg(BitmapSource bitmap, int quality)
    {
        if (bitmap is null)
            throw new ArgumentNullException(nameof(bitmap));

        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Valoración en texto `n/5`; 0 → `0/5`. Los glifos ★☆ no existen en Arial.</summary>
    public static string RatingText(int rating) =>
        Math.Clamp(rating, 0, 5).ToString(CultureInfo.InvariantCulture) + "/5";

    /// <summary>Caras confirmadas con nombre de persona: (nombre, rectángulo normalizado).</summary>
    public static IReadOnlyList<(string Name, NormRect Rect)> ConfirmedPeople(CollectionSession session, long photoId)
    {
        if (session is null)
            throw new ArgumentNullException(nameof(session));

        var people = new List<(string Name, NormRect Rect)>();
        foreach (Face face in session.Db.Catalog.GetFacesForPhoto(photoId))
        {
            if (face.State != FaceState.Confirmed || face.PersonId is not long personId)
                continue;

            string? name = session.Db.Catalog.GetPerson(personId)?.Name;
            if (!string.IsNullOrWhiteSpace(name))
                people.Add((name, face.Rect));
        }
        return people;
    }

    /// <summary>Dimensiones en píxeles tras aplicar la rotación de usuario (90/270 intercambian).</summary>
    public static (int Width, int Height) RotateDimensions(int width, int height, int userRotation) =>
        NormalizeRotation(userRotation) is 90 or 270 ? (height, width) : (width, height);

    /// <summary>Rectángulo normalizado tras aplicar la rotación de usuario en sentido horario.</summary>
    public static NormRect RotateRect(NormRect rect, int userRotation) =>
        NormalizeRotation(userRotation) switch
        {
            0 => rect,
            90 => new NormRect(1 - rect.Y - rect.H, rect.X, rect.H, rect.W),
            180 => new NormRect(1 - rect.X - rect.W, 1 - rect.Y - rect.H, rect.W, rect.H),
            _ => new NormRect(rect.Y, 1 - rect.X - rect.W, rect.H, rect.W),
        };

    /// <summary>Normaliza a {0,90,180,270} y rechaza valores intermedios.</summary>
    private static int NormalizeRotation(int userRotation)
    {
        int normalized = ((userRotation % 360) + 360) % 360;
        if (normalized is not (0 or 90 or 180 or 270))
            throw new ArgumentException(
                $"La rotación de usuario debe ser múltiplo de 90; se recibió {userRotation}.", nameof(userRotation));
        return normalized;
    }

    /// <summary>
    /// Solo se puede escribir dentro de la colección bajo `_argos\`; fuera de ella, en
    /// cualquier carpeta. Se comprueba tanto el directorio de destino como la ruta de un PDF.
    /// </summary>
    public static void EnsureAllowedDestination(CollectionSession session, string destination)
    {
        if (session is null)
            throw new ArgumentNullException(nameof(session));
        if (string.IsNullOrWhiteSpace(destination))
            throw new ArgumentException("Falta la ruta de destino de la exportación.", nameof(destination));

        string full = Path.GetFullPath(destination);
        if (IsUnder(full, session.RootPath) && !IsUnder(full, session.ArgosDir))
            throw new ArgumentException("No se puede exportar dentro de la colección fuera de _argos; elige otra carpeta.");
    }

    private static bool IsUnder(string path, string directory)
    {
        string normalized = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string root = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalized.Equals(root, StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Ruta absoluta de una foto dentro de la colección.</summary>
    public static string AbsolutePath(CollectionSession session, string relPath) =>
        Path.Combine(session.RootPath, relPath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>Devuelve una ruta libre en <paramref name="directory"/>, añadiendo ` (2)`, ` (3)`… si existe.</summary>
    public static string UniquePath(string directory, string fileName)
    {
        string candidate = Path.Combine(directory, fileName);
        if (!File.Exists(candidate))
            return candidate;

        string stem = Path.GetFileNameWithoutExtension(fileName);
        string extension = Path.GetExtension(fileName);
        for (int index = 2; ; index++)
        {
            candidate = Path.Combine(directory,
                string.Format(CultureInfo.InvariantCulture, "{0} ({1}){2}", stem, index, extension));
            if (!File.Exists(candidate))
                return candidate;
        }
    }

    /// <summary>Crea el directorio de destino de un PDF y devuelve una ruta libre, sin sobrescribir.</summary>
    public static string PreparePdfTarget(string pdfPath)
    {
        string full = Path.GetFullPath(pdfPath);
        string directory = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(directory);
        return UniquePath(directory, Path.GetFileName(full));
    }

    /// <summary>Sustituye los caracteres inválidos para un nombre de fichero.</summary>
    public static string Sanitize(string fileName)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var buffer = new System.Text.StringBuilder(fileName.Length);
        foreach (char character in fileName)
            buffer.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);

        string cleaned = buffer.ToString().Trim();
        return cleaned.Length == 0 ? "export.jpg" : cleaned;
    }

    /// <summary>Notifica el progreso si hay observador.</summary>
    public static void Report(IProgress<ExportProgress>? progress, int done, int total, string? current) =>
        progress?.Report(new ExportProgress(done, total, current));

    /// <summary>Lanza si se canceló la operación.</summary>
    public static void ThrowIfCancelled(CancellationToken ct) => ct.ThrowIfCancellationRequested();
}
