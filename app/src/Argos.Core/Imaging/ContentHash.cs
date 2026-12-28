using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;

namespace Argos.Core.Imaging;

/// <summary>Huella de contenido para reconciliar ficheros movidos o renombrados.</summary>
public static class ContentHash
{
    private const int Window = 64 * 1024;

    /// <summary>
    /// SHA-256 hexadecimal de (tamaño int64 little-endian ‖ primeros 64 KiB ‖ últimos 64 KiB).
    /// Para ficheros de 64 KiB o menos se usa el contenido completo una sola vez.
    /// </summary>
    public static string Compute(string path)
    {
        if (path is null)
            throw new ArgumentNullException(nameof(path));

        using FileStream stream = new(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1 << 16, FileOptions.SequentialScan);

        long length = stream.Length;
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        Span<byte> lengthBytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64LittleEndian(lengthBytes, length);
        hash.AppendData(lengthBytes);

        byte[] buffer = new byte[Window];
        int firstCount = (int)Math.Min(Window, length);
        ReadExactly(stream, buffer, firstCount);
        hash.AppendData(buffer, 0, firstCount);

        if (length > Window)
        {
            stream.Seek(-Window, SeekOrigin.End);
            ReadExactly(stream, buffer, Window);
            hash.AppendData(buffer, 0, Window);
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void ReadExactly(Stream stream, byte[] buffer, int count)
    {
        int read = 0;
        while (read < count)
        {
            int chunk = stream.Read(buffer, read, count - read);
            if (chunk == 0)
                throw new EndOfStreamException("El fichero cambió mientras se calculaba su huella.");
            read += chunk;
        }
    }
}
