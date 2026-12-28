using System;
using System.Collections.Generic;
using System.IO;

namespace Argos.Core.Model;

/// <summary>Extensiones de imagen admitidas, incluidas las RAW.</summary>
public static class MediaFormats
{
    private static readonly HashSet<string> ImageExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".jpe", ".png", ".tif", ".tiff", ".bmp", ".gif", ".webp", ".heic", ".heif", ".jxr",
    };

    private static readonly HashSet<string> RawExtensionSet = new(StringComparer.OrdinalIgnoreCase)
    {
        ".arw", ".cr2", ".cr3", ".nef", ".dng", ".orf", ".rw2", ".raf", ".pef", ".srw",
    };

    /// <summary>Extensiones de imagen convencional.</summary>
    public static IReadOnlyCollection<string> ImageExtensions { get; } = ImageExtensionSet;

    /// <summary>Extensiones de imagen RAW.</summary>
    public static IReadOnlyCollection<string> RawExtensions { get; } = RawExtensionSet;

    /// <summary>Verdadero si el nombre tiene extensión de imagen o RAW.</summary>
    public static bool IsImage(string fileName) => Matches(fileName, ImageExtensionSet) || IsRaw(fileName);

    /// <summary>Verdadero si el nombre tiene extensión RAW.</summary>
    public static bool IsRaw(string fileName) => Matches(fileName, RawExtensionSet);

    private static bool Matches(string fileName, HashSet<string> extensions)
    {
        if (string.IsNullOrEmpty(fileName))
            return false;

        string extension = Path.GetExtension(fileName);
        return !string.IsNullOrEmpty(extension) && extensions.Contains(extension);
    }
}
