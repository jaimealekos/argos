using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using Argos.App.Tests.Base;
using Argos.Core.Settings;

namespace Argos.App.Tests.Settings;

/// <summary>Servidor falso de la descarga del modelo: sin red y con velocidad controlada.</summary>
internal sealed class WhisperFakeHandler : HttpMessageHandler
{
    /// <summary>Huella que anuncia la cabecera X-Linked-ETag, o null para no anunciarla.</summary>
    public string? ServerHash { get; set; }

    /// <summary>Tamaño que anuncia X-Linked-Size, o null para no anunciarlo.</summary>
    public long? ServerSize { get; set; }

    /// <summary>Bytes que devuelve una descarga completa.</summary>
    public long ContentSize { get; set; } = 8L * 1024 * 1024;

    /// <summary>Espera entre trozos; deja la descarga en curso para observarla.</summary>
    public TimeSpan ChunkDelay { get; set; }

    /// <summary>Estado HTTP de la descarga.</summary>
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    /// <summary>Cuerpo exacto que devuelve la descarga; null usa ceros del tamaño configurado.</summary>
    public byte[]? Body { get; set; }

    /// <summary>Excepción que lanza el manejador para probar fallos no HTTP.</summary>
    public Exception? Throw { get; set; }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Throw is not null)
            throw Throw;

        if (request.Method == HttpMethod.Head)
        {
            var head = new HttpResponseMessage(HttpStatusCode.OK);
            if (ServerHash is not null)
                head.Headers.TryAddWithoutValidation("X-Linked-ETag", ServerHash);
            if (ServerSize is long size)
                head.Headers.TryAddWithoutValidation("X-Linked-Size",
                    size.ToString(CultureInfo.InvariantCulture));
            return Task.FromResult(head);
        }

        var response = new HttpResponseMessage(Status);
        if (Status == HttpStatusCode.OK)
        {
            if (Body is not null)
            {
                var body = new ByteArrayContent(Body);
                body.Headers.ContentLength = Body.Length;
                response.Content = body;
            }
            else
            {
                var content = new StreamContent(new SlowZeroStream(ContentSize, ChunkDelay));
                content.Headers.ContentLength = ContentSize;
                response.Content = content;
            }
        }

        return Task.FromResult(response);
    }
}

/// <summary>Flujo de ceros que entrega trozos con una espera para poder ver la descarga en curso.</summary>
internal sealed class SlowZeroStream : Stream
{
    private const int Chunk = 64 * 1024;
    private readonly long _length;
    private readonly TimeSpan _delay;
    private long _position;

    public SlowZeroStream(long length, TimeSpan delay)
    {
        _length = length;
        _delay = delay;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_position >= _length)
            return 0;

        if (_delay > TimeSpan.Zero)
            await Task.Delay(_delay, cancellationToken);

        int count = (int)Math.Min(buffer.Length, Math.Min(_length - _position, Chunk));
        buffer.Span[..count].Clear();
        _position += count;
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Ajustes y esperas compartidos por las pruebas del modelo de voz en la App.</summary>
internal static class WhisperTestSupport
{
    /// <summary>Configura la colección temporal como carpeta de modelos, con el tamaño de prueba indicado.</summary>
    public static AppSettingsStore Settings(TempCollection tmp, long size = 8L * 1024 * 1024,
        string? sha256 = null, int maxAttempts = 200)
    {
        var store = new AppSettingsStore(tmp.SettingsPath);
        AppSettings settings = store.Load() with
        {
            ModelsPath = tmp.Root,
            Transcriber = new TranscriberSettings
            {
                ModelUrl = "https://example.test/ggml-large-v3.bin",
                ModelSize = size,
                ModelSha256 = sha256 ?? new string('0', 64),
                MaxAttempts = maxAttempts,
            },
        };
        store.Save(settings);
        return store;
    }

    /// <summary>Ruta del modelo instalado en la carpeta de prueba.</summary>
    public static string InstalledPath(string root) =>
        Path.Combine(root, "whisper", TranscriberSettings.ModelFileName);

    /// <summary>Espera a que se cumpla la condición, sin red ni ventanas.</summary>
    public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("La condición no se cumplió a tiempo.");
            await Task.Delay(20);
        }
    }
}
