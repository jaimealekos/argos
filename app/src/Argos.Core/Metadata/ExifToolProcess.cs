using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Argos.Core.Metadata;

/// <summary>Lanza una orden a ExifTool y devuelve su salida estándar.</summary>
public interface IExifTool : IAsyncDisposable
{
    /// <summary>
    /// Ejecuta una orden con sus argumentos (uno por elemento, sin comillas) y devuelve la salida
    /// estándar. Lanza <see cref="ExifToolException"/> con el texto de error si la orden falla.
    /// </summary>
    Task<string> ExecuteAsync(IReadOnlyList<string> args, CancellationToken ct);
}

/// <summary>Error devuelto por ExifTool al ejecutar una orden.</summary>
public sealed class ExifToolException : Exception
{
    public ExifToolException(string message) : base(message)
    {
        Reason = message;
    }

    public ExifToolException(string message, Exception innerException) : base(message, innerException)
    {
        Reason = message;
    }

    /// <summary>Crea el error con el mensaje completo (para el log) y el motivo corto de ExifTool.</summary>
    public ExifToolException(string message, string reason, Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
    }

    /// <summary>Lo que dijo ExifTool, sin la orden ni la ruta: lo que se enseña a la persona.</summary>
    public string Reason { get; }
}

/// <summary>No se encontró el ejecutable de ExifTool.</summary>
public sealed class ExifToolNotFoundException : Exception
{
    public ExifToolNotFoundException(string message) : base(message)
    {
    }
}

/// <summary>
/// Un proceso de ExifTool en modo `-stay_open True -@ -`: las órdenes se envían por la entrada
/// estándar, una detrás de otra, y se reinicia solo si el proceso muere o se cancela la orden.
/// </summary>
public sealed class ExifToolProcess : IExifTool
{
    private const string Ready = "{ready}";

    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromMinutes(2);

    private readonly string _exePath;
    private readonly string? _configPath;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly StringBuilder _stderr = new();
    private readonly object _stderrLock = new();

    private Process? _process;
    private StreamWriter? _stdin;
    private StreamReader? _stdout;
    private StreamReader? _stderrReader;
    private Task? _stderrPump;
    private TaskCompletionSource? _stderrReady;
    private IntPtr _job;
    private bool _disposed;

    /// <summary>
    /// Crea el proceso; se arranca en la primera orden. <paramref name="configPath"/> declara
    /// etiquetas propias (por ejemplo <c>argos.config</c>) y se pasa a ExifTool como primer
    /// argumento, antes de <c>-stay_open</c>: dentro del fichero de órdenes ExifTool la ignora.
    /// </summary>
    public ExifToolProcess(string exePath, string? configPath = null)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            throw new ArgumentException("Falta la ruta de ExifTool.", nameof(exePath));
        _exePath = exePath;
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            _configPath = Path.GetFullPath(configPath);
            if (!File.Exists(_configPath))
                throw new FileNotFoundException($"No se encuentra el fichero de configuración de ExifTool «{_configPath}».", _configPath);
        }
    }

    /// <inheritdoc />
    public async Task<string> ExecuteAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(args);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    return await ExecuteOnceAsync(args, ct).ConfigureAwait(false);
                }
                catch (ExifToolException)
                {
                    throw;
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
                {
                    Restart();
                    if (attempt == 1)
                        throw new ExifToolException(Describe(args, "el proceso de ExifTool se cerró: " + ex.Message),
                            "el proceso de ExifTool se cerró: " + ex.Message, ex);
                }
            }

            throw new ExifToolException(Describe(args, "ExifTool no respondió."), "ExifTool no respondió.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return;
            _disposed = true;

            try
            {
                if (_process is { HasExited: false } && _stdin is not null)
                {
                    await _stdin.WriteAsync("-stay_open\nFalse\n").ConfigureAwait(false);
                    await _stdin.FlushAsync().ConfigureAwait(false);
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try
                    {
                        await _process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Si no termina a tiempo, se cierra a la fuerza.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException)
            {
                // El proceso ya no está; no hay nada que cerrar.
            }
            finally
            {
                Restart();
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }

    private async Task<string> ExecuteOnceAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        EnsureStarted();
        var stderrReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _stderrReady, stderrReady);
        lock (_stderrLock)
            _stderr.Clear();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ReadyTimeout);

        try
        {
            foreach (string arg in args)
                await _stdin!.WriteLineAsync(arg).ConfigureAwait(false);
            await _stdin!.WriteLineAsync("-echo4").ConfigureAwait(false);
            await _stdin!.WriteLineAsync(Ready).ConfigureAwait(false);
            await _stdin!.WriteLineAsync("-execute").ConfigureAwait(false);
            await _stdin.FlushAsync().ConfigureAwait(false);

            var output = new StringBuilder();
            while (true)
            {
                string? line = await _stdout!.ReadLineAsync(timeout.Token).ConfigureAwait(false);
                if (line is null)
                    throw new IOException("ExifTool cerró la salida estándar.");
                if (line.Trim() == Ready)
                    break;
                output.AppendLine(line);
            }

            // El mismo texto va por la salida de error: cuando llega, ExifTool ya ha volcado
            // todo lo que tenía que decir de esta orden en las dos tuberías.
            await stderrReady.Task.WaitAsync(timeout.Token).ConfigureAwait(false);

            string error;
            lock (_stderrLock)
                error = _stderr.ToString();

            string stdout = output.ToString();
            if (error.Contains("Error:", StringComparison.OrdinalIgnoreCase))
                throw new ExifToolException(Describe(args, error.Trim()), error.Trim());

            // Una etiqueta no declarada (o un -config ignorado) solo produce un aviso: para Argos
            // es un fallo, porque el dato no se ha escrito aunque ExifTool termine con éxito.
            string warning = error + stdout;
            if (warning.Contains("not defined", StringComparison.OrdinalIgnoreCase) ||
                warning.Contains("Ignored -config", StringComparison.OrdinalIgnoreCase))
            {
                throw new ExifToolException(Describe(args, warning.Trim()), warning.Trim());
            }

            return stdout.TrimEnd('\r', '\n');
        }
        catch (OperationCanceledException)
        {
            // Tras cancelar o agotar el tiempo, el proceso queda a medias: se tira y se arranca otro.
            Restart();
            throw;
        }
    }

    private void EnsureStarted()
    {
        if (_process is { HasExited: false })
            return;
        if (_process is not null)
            Restart();

        string config = _configPath is null
            ? string.Empty
            : "-config \"" + _configPath.Replace("\"", "\\\"", StringComparison.Ordinal) + "\" ";
        var startInfo = new ProcessStartInfo
        {
            FileName = _exePath,
            Arguments = config + "-stay_open True -@ -",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        try
        {
            _process = Process.Start(startInfo) ?? throw new InvalidOperationException("No arrancó el proceso.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new ExifToolNotFoundException(
                $"No se pudo arrancar ExifTool en '{_exePath}': {ex.Message}. Indica su ruta en Ajustes " +
                "o instala digiKam (C:\\Program Files\\digiKam).");
        }

        _stdin = _process.StandardInput;
        _stdout = _process.StandardOutput;
        _stderrReader = _process.StandardError;
        _job = NativeJob.CreateKillOnClose();
        if (_job != IntPtr.Zero && !NativeJob.Assign(_job, _process.Handle))
        {
            NativeJob.Close(_job);
            _job = IntPtr.Zero;
        }
        StartStderrPump();
    }

    private void StartStderrPump()
    {
        StreamReader reader = _stderrReader!;
        _stderrPump = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line is null)
                        return;
                    if (line.Trim() == Ready)
                    {
                        TaskCompletionSource? ready = Volatile.Read(ref _stderrReady);
                        ready?.TrySetResult();
                        continue;
                    }

                    lock (_stderrLock)
                        _stderr.AppendLine(line);
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // El proceso se cerró; lo que hubiera en el búfer ya se ha leído.
            }
        });
    }

    private void Restart()
    {
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Ya estaba cerrado.
        }

        _stdin?.Dispose();
        _stdout?.Dispose();
        _stderrReader?.Dispose();
        _process?.Dispose();
        if (_job != IntPtr.Zero)
        {
            NativeJob.Close(_job);
            _job = IntPtr.Zero;
        }

        _stdin = null;
        _stdout = null;
        _stderrReader = null;
        _process = null;
        _stderrPump = null;
        Volatile.Write(ref _stderrReady, null);
    }

    private static string Describe(IReadOnlyList<string> args, string error)
    {
        string command = string.Join(' ', args);
        string file = args.Count > 0 ? args[^1] : "(sin fichero)";
        return $"ExifTool falló sobre '{file}' con la orden «{command}»: {error}";
    }

    /// <summary>Job Object de Windows con kill-on-close: no quedan procesos huérfanos.</summary>
    private static class NativeJob
    {
        private const uint KillOnJobClose = 0x00002000;
        private const int ExtendedLimitInformationClass = 9;

        public static IntPtr CreateKillOnClose()
        {
            IntPtr job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
                return IntPtr.Zero;

            var info = new JobObjectExtendedLimitInformation();
            info.BasicLimitInformation.LimitFlags = KillOnJobClose;
            int length = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
            IntPtr pointer = Marshal.AllocHGlobal(length);
            try
            {
                Marshal.StructureToPtr(info, pointer, fDeleteOld: false);
                if (!SetInformationJobObject(job, ExtendedLimitInformationClass, pointer, (uint)length))
                {
                    CloseHandle(job);
                    return IntPtr.Zero;
                }
                return job;
            }
            finally
            {
                Marshal.FreeHGlobal(pointer);
            }
        }

        public static bool Assign(IntPtr job, IntPtr process) => AssignProcessToJobObject(job, process);

        public static void Close(IntPtr job) => CloseHandle(job);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectBasicLimitInformation
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IoCounters
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JobObjectExtendedLimitInformation
        {
            public JobObjectBasicLimitInformation BasicLimitInformation;
            public IoCounters IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }
    }
}
