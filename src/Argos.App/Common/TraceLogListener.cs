using System.Diagnostics;
using System.Globalization;

namespace Argos.App.Common;

/// <summary>
/// Lleva al registro del día todo lo que la aplicación traza con <see cref="Trace"/> (avisos de
/// escaneo, miniaturas, metadatos, caras…), que sin él se perdía (tarea 148).
/// </summary>
public sealed class TraceLogListener : TraceListener
{
    private readonly Action<string> _write;

    /// <summary>Crea el listener; <paramref name="write"/> recibe cada línea ya formateada.</summary>
    public TraceLogListener(Action<string> write)
    {
        _write = write ?? throw new ArgumentNullException(nameof(write));
    }

    /// <inheritdoc />
    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id,
        string? message) =>
        _write($"{Label(eventType)}: {message}");

    /// <inheritdoc />
    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id,
        string? format, params object?[]? args) =>
        _write($"{Label(eventType)}: {Format(format, args)}");

    /// <inheritdoc />
    public override void Write(string? message) => _write(message ?? string.Empty);

    /// <inheritdoc />
    public override void WriteLine(string? message) => _write(message ?? string.Empty);

    private static string Format(string? format, object?[]? args) =>
        format is null ? string.Empty
        : args is { Length: > 0 } ? string.Format(CultureInfo.InvariantCulture, format, args)
        : format;

    private static string Label(TraceEventType type) => type switch
    {
        TraceEventType.Critical => "Crítico",
        TraceEventType.Error => "Error",
        TraceEventType.Warning => "Aviso",
        TraceEventType.Information => "Info",
        _ => type.ToString(),
    };
}
