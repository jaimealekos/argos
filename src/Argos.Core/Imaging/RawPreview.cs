using System.IO;

namespace Argos.Core.Imaging;

/// <summary>Extrae la previa JPEG embebida de un RAW (familia TIFF y Fujifilm RAF).</summary>
internal static class RawPreview
{
    /// <summary>
    /// Previa embebida: bytes JPEG, tamaño y orientación EXIF. <c>ContainerTaken</c> es el
    /// DateTimeOriginal del propio RAW (texto EXIF «AAAA:MM:DD hh:mm:ss») o null; manda sobre el de
    /// la previa, que las herramientas como exiftool no reescriben (tarea 45).
    /// </summary>
    internal readonly record struct Preview(byte[] Jpeg, int Width, int Height, int Orientation, string? ContainerTaken);

    private const int MaxJpegBytes = 64 * 1024 * 1024;
    private const int HeaderProbeBytes = 64 * 1024;
    private const int MaxIfdDepth = 4;
    private const int MaxIfdEntries = 4096;
    private const int MaxSubIfds = 16;
    private const int TiffHeaderSize = 8;
    private const int MaxAsciiBytes = 64;
    private const int RafHeaderProbeBytes = 0x60;
    private const int RafPreviewOffset = 0x54;
    private const int RafPreviewLength = 0x58;
    private const int SonyPreviewPadding = 32;

    private sealed class Candidate
    {
        public long Offset;
        public int Length;
        public int Width;
        public int Height;
        public int Orientation;
        public bool Parsed;
    }

    /// <summary>Devuelve la previa JPEG más grande, o null si no hay ninguna legible.</summary>
    public static Preview? TryExtract(string path)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));

        // Abrir propaga FileNotFoundException/IOException si el RAW no existe o está bloqueado.
        using var file = new RawFile(path);
        if (file.Length < 16)
            return null;

        var candidates = new List<Candidate>(8);
        int containerOrientation = 0;
        string? containerTaken = null;
        if (!TryScan(file, candidates, ref containerOrientation, ref containerTaken))
            return null;

        Candidate? best = SelectBest(file, candidates);
        if (best is null)
            return null;

        byte[]? jpeg = file.TryRead(best.Offset, best.Length);
        if (jpeg is null)
            return null;

        int orientation = best.Orientation is >= 1 and <= 8 ? best.Orientation
            : containerOrientation is >= 1 and <= 8 ? containerOrientation
            : 1;
        return new Preview(jpeg, best.Width, best.Height, orientation, containerTaken);
    }

    /// <summary>Recorre el contenedor y llena la lista de candidatos a previa.</summary>
    private static bool TryScan(RawFile file, List<Candidate> candidates, ref int containerOrientation,
        ref string? containerTaken)
    {
        byte[]? header = file.TryRead(0, (int)Math.Min(file.Length, RafHeaderProbeBytes));
        if (header is null || header.Length < 8)
            return false;

        if (IsFujiRaf(header))
        {
            AddRaf(file, candidates);
            return true;
        }

        if (IsTiff(header))
        {
            bool big = header[0] == 'M';
            long ifd0 = ReadU32(header, 4, big);
            WalkIfd(file, big, ifd0, 0, new HashSet<long>(), candidates, ref containerOrientation, ref containerTaken);
            return true;
        }

        return false;
    }

    /// <summary>Valida cada candidato por su cabecera JPEG y se queda con el mayor.</summary>
    private static Candidate? SelectBest(RawFile file, List<Candidate> candidates)
    {
        Candidate? best = null;
        foreach (Candidate candidate in candidates)
        {
            if (candidate.Offset < TiffHeaderSize || candidate.Length < 8 || candidate.Length > MaxJpegBytes)
                continue;
            if (candidate.Offset + candidate.Length > file.Length)
                continue;

            if (!TryParseJpeg(file, candidate.Offset, candidate.Length, out int width, out int height, out int orientation))
            {
                long paddedOffset = candidate.Offset + SonyPreviewPadding;
                int paddedLength = candidate.Length - SonyPreviewPadding;
                if (paddedLength < 8 ||
                    !TryParseJpeg(file, paddedOffset, paddedLength, out width, out height, out orientation))
                    continue;

                candidate.Offset = paddedOffset;
                candidate.Length = paddedLength;
            }

            candidate.Width = width;
            candidate.Height = height;
            candidate.Orientation = orientation;
            candidate.Parsed = true;
            if (best is null || (long)candidate.Width * candidate.Height > (long)best.Width * best.Height)
                best = candidate;
        }
        return best;
    }

    private static void WalkIfd(RawFile file, bool big, long ifdOffset, int depth, HashSet<long> visited,
        List<Candidate> candidates, ref int containerOrientation, ref string? containerTaken)
    {
        if (depth > MaxIfdDepth || ifdOffset < TiffHeaderSize || !visited.Add(ifdOffset))
            return;

        byte[]? countBytes = file.TryRead(ifdOffset, 2);
        if (countBytes is null)
            return;
        int count = ReadU16(countBytes, 0, big);
        if (count <= 0 || count > MaxIfdEntries)
            return;

        long entriesStart = ifdOffset + 2;
        byte[]? entries = file.TryRead(entriesStart, count * 12);
        if (entries is null)
            return;
        long entriesEnd = entriesStart + (long)count * 12;
        byte[]? nextBytes = file.TryRead(entriesEnd, 4);
        if (nextBytes is null)
            return;

        long jpegOffset = -1, jpegLength = -1;
        long stripOffset = -1, stripLength = -1;
        long panasonicOffset = -1, panasonicLength = -1;
        long sonyOffset = -1, sonyLength = -1;

        for (int i = 0; i < count; i++)
        {
            int entry = i * 12;
            int tag = ReadU16(entries, entry, big);
            int type = ReadU16(entries, entry + 2, big);
            long items = ReadU32(entries, entry + 4, big);
            long valueOffset = ReadU32(entries, entry + 8, big);
            bool inline = TypeSize(type) * items <= 4;
            long dataOffset = inline ? entriesStart + entry + 8 : valueOffset;

            switch (tag)
            {
                case 0x0112 when containerOrientation == 0 && type == 3:
                    int candidate = inline ? ReadU16(entries, entry + 8, big) : ReadU16At(file, dataOffset, big);
                    if (candidate is >= 1 and <= 8)
                        containerOrientation = candidate;
                    break;
                case 0x9003 when containerTaken is null && type == 2:
                    containerTaken = ReadAscii(file, entries, entry, dataOffset, inline, items);
                    break;
                case 0x0111 when items == 1:
                    stripOffset = ReadValue32(file, entries, entry, dataOffset, inline, big);
                    break;
                case 0x0117 when items == 1:
                    stripLength = ReadValue32(file, entries, entry, dataOffset, inline, big);
                    break;
                case 0x0201:
                    jpegOffset = ReadValue32(file, entries, entry, dataOffset, inline, big);
                    break;
                case 0x0202 when items == 1:
                    jpegLength = ReadValue32(file, entries, entry, dataOffset, inline, big);
                    break;
                case 0x014A:
                    for (long k = 0; k < Math.Min(items, MaxSubIfds); k++)
                    {
                        long sub = inline
                            ? ReadU32(entries, entry + 8 + (int)k * 4, big)
                            : ReadU32At(file, valueOffset + k * 4, big);
                        WalkIfd(file, big, sub, depth + 1, visited, candidates, ref containerOrientation, ref containerTaken);
                    }
                    break;
                case 0x8769:
                    WalkIfd(file, big, ReadValue32(file, entries, entry, dataOffset, inline, big),
                        depth + 1, visited, candidates, ref containerOrientation, ref containerTaken);
                    break;
                case 0x002E or 0x0127:
                    panasonicOffset = dataOffset;
                    panasonicLength = items;
                    break;
                case 0x2001:
                    sonyOffset = dataOffset;
                    sonyLength = items;
                    break;
            }
        }

        Add(candidates, jpegOffset, jpegLength);
        Add(candidates, stripOffset, stripLength);
        Add(candidates, panasonicOffset, panasonicLength);
        Add(candidates, sonyOffset, sonyLength);

        long next = ReadU32(nextBytes, 0, big);
        if (next != 0 && next < file.Length)
            WalkIfd(file, big, next, depth + 1, visited, candidates, ref containerOrientation, ref containerTaken);
    }

    /// <summary>Texto ASCII de una entrada TIFF, sin el nulo final; null si no se puede leer.</summary>
    private static string? ReadAscii(RawFile file, byte[] entries, int entry, long dataOffset, bool inline, long items)
    {
        if (items <= 0 || items > MaxAsciiBytes)
            return null;
        byte[]? bytes = inline ? entries[(entry + 8)..(entry + 8 + (int)items)] : file.TryRead(dataOffset, (int)items);
        if (bytes is null)
            return null;
        string text = System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\0', ' ');
        return text.Length == 0 ? null : text;
    }

    private static void Add(List<Candidate> candidates, long offset, long length)
    {
        if (offset > 0 && length > 0)
            candidates.Add(new Candidate { Offset = offset, Length = (int)Math.Min(length, int.MaxValue) });
    }

    private static void AddRaf(RawFile file, List<Candidate> candidates)
    {
        long offset = ReadU32At(file, RafPreviewOffset, big: true);
        long length = ReadU32At(file, RafPreviewLength, big: true);
        if (offset > TiffHeaderSize && length > 0 && offset + length <= file.Length)
            candidates.Add(new Candidate { Offset = offset, Length = (int)Math.Min(length, int.MaxValue) });
    }

    private static bool TryParseJpeg(RawFile file, long start, int length, out int width, out int height, out int orientation)
    {
        width = 0;
        height = 0;
        orientation = 0;

        byte[]? head = file.TryRead(start, Math.Min(length, HeaderProbeBytes));
        if (head is null || head.Length < 4 || head[0] != 0xFF || head[1] != 0xD8)
            return false;

        int p = 2;
        while (p + 1 < head.Length)
        {
            if (head[p] != 0xFF)
            {
                p++;
                continue;
            }
            while (p < head.Length && head[p] == 0xFF)
                p++;
            if (p >= head.Length)
                break;

            int marker = head[p++];
            if (marker is 0x01 or 0xD8 || marker is >= 0xD0 and <= 0xD7)
                continue;
            if (marker is 0xD9 or 0xDA)
                break;
            if (p + 2 > head.Length)
                break;

            int segmentLength = (head[p] << 8) | head[p + 1];
            if (segmentLength < 2)
                break;

            int payload = p + 2;
            int payloadLength = Math.Min(segmentLength - 2, head.Length - payload);
            bool isSof = marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC);
            if (isSof && width == 0 && payload + 5 <= head.Length)
            {
                height = (head[payload + 1] << 8) | head[payload + 2];
                width = (head[payload + 3] << 8) | head[payload + 4];
            }
            else if (marker == 0xE1 && orientation == 0 && payloadLength > 8 &&
                     head[payload] == 'E' && head[payload + 1] == 'x' && head[payload + 2] == 'i' &&
                     head[payload + 3] == 'f' && head[payload + 4] == 0)
            {
                orientation = OrientationFromTiff(head, payload + 6, payload + payloadLength);
            }

            long next = (long)p + segmentLength;
            if (next <= p || next > head.Length)
                break;
            p = (int)next;
        }

        return width > 0 && height > 0;
    }

    private static int OrientationFromTiff(byte[] b, int start, int end)
    {
        if (start + 8 > end)
            return 0;
        bool big;
        if (b[start] == 'I' && b[start + 1] == 'I')
            big = false;
        else if (b[start] == 'M' && b[start + 1] == 'M')
            big = true;
        else
            return 0;

        long ifd = ReadU32(b, start + 4, big);
        long absolute = start + ifd;
        if (absolute < start || absolute + 2 > end)
            return 0;
        int count = ReadU16(b, (int)absolute, big);
        if (count <= 0 || count > MaxIfdEntries)
            return 0;

        for (int i = 0; i < count; i++)
        {
            long entry = absolute + 2 + i * 12L;
            if (entry + 12 > end)
                break;
            if (ReadU16(b, (int)entry, big) != 0x0112 || ReadU16(b, (int)entry + 2, big) != 3)
                continue;
            int value = ReadU16(b, (int)entry + 8, big);
            return value is >= 1 and <= 8 ? value : 0;
        }
        return 0;
    }

    private static long ReadValue32(RawFile file, byte[] entries, int entry, long dataOffset, bool inline, bool big) =>
        inline ? ReadU32(entries, entry + 8, big) : ReadU32At(file, dataOffset, big);

    private static int ReadU16At(RawFile file, long offset, bool big)
    {
        byte[]? bytes = file.TryRead(offset, 2);
        return bytes is null ? 0 : ReadU16(bytes, 0, big);
    }

    private static uint ReadU32At(RawFile file, long offset, bool big)
    {
        byte[]? bytes = file.TryRead(offset, 4);
        return bytes is null ? 0 : ReadU32(bytes, 0, big);
    }

    private static bool IsTiff(byte[] b) =>
        (b[0] == 'I' && b[1] == 'I') || (b[0] == 'M' && b[1] == 'M');

    private static bool IsFujiRaf(byte[] b) =>
        b[0] == 'F' && b[1] == 'U' && b[2] == 'J' && b[3] == 'I' && b[4] == 'F' && b[5] == 'I' && b[6] == 'L' && b[7] == 'M';

    private static int TypeSize(int type) => type switch
    {
        1 or 2 or 6 or 7 => 1,
        3 or 8 => 2,
        4 or 9 or 11 or 13 => 4,
        5 or 10 or 12 => 8,
        _ => 0,
    };

    private static int ReadU16(byte[] b, int offset, bool big)
    {
        if (offset < 0 || offset + 2 > b.Length)
            return 0;
        return big ? (b[offset] << 8) | b[offset + 1] : (b[offset + 1] << 8) | b[offset];
    }

    private static uint ReadU32(byte[] b, int offset, bool big)
    {
        if (offset < 0 || offset + 4 > b.Length)
            return 0;
        return big
            ? ((uint)b[offset] << 24) | ((uint)b[offset + 1] << 16) | ((uint)b[offset + 2] << 8) | b[offset + 3]
            : ((uint)b[offset + 3] << 24) | ((uint)b[offset + 2] << 16) | ((uint)b[offset + 1] << 8) | b[offset];
    }

    /// <summary>Acceso aleatorio de solo lectura sobre el RAW, con lectura compartida.</summary>
    private sealed class RawFile : IDisposable
    {
        private readonly FileStream _stream;

        public RawFile(string path) => _stream = ImageProbe.OpenRead(path);

        public long Length => _stream.Length;

        public byte[]? TryRead(long offset, int count)
        {
            if (count < 0 || offset < 0 || offset + count > _stream.Length)
                return null;

            byte[] buffer = new byte[count];
            _stream.Position = offset;
            int read = 0;
            while (read < count)
            {
                int chunk = _stream.Read(buffer, read, count - read);
                if (chunk == 0)
                    return null;
                read += chunk;
            }
            return buffer;
        }

        public void Dispose() => _stream.Dispose();
    }
}
