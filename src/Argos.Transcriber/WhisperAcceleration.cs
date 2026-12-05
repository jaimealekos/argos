using System.Globalization;
using System.Text.RegularExpressions;

namespace Argos.Transcriber;

/// <summary>Aceleración usada por Whisper: GPU por Vulkan o CPU.</summary>
internal sealed record AccelerationInfo(bool UsesGpu, string DeviceName, int Threads)
{
    /// <summary>Nombre que se publica en el protocolo: «Vulkan» o «CPU».</summary>
    public string Device => UsesGpu ? "Vulkan" : "CPU";
}

/// <summary>Deduce la aceleración usada a partir de las líneas de registro de Whisper.net.</summary>
internal static class WhisperLogParser
{
    private const string VulkanPrefix = "Vulkan";

    private static readonly Regex ModelLoadPattern = new(
        @"^whisper_model_load:\s+(\S+) total size",
        RegexOptions.CultureInvariant);

    private static readonly Regex VulkanDevicePattern = new(
        @"^ggml_vulkan:\s*(\d+)\s*=\s*(.+)$",
        RegexOptions.CultureInvariant);

    /// <summary>Devuelve GPU o CPU según la línea de carga del modelo; manda la de Vulkan.</summary>
    public static AccelerationInfo Parse(IEnumerable<string> logLines, int threads)
    {
        var hasVulkanLoad = false;
        var vulkanIndex = -1;
        var deviceNames = new Dictionary<int, string>();

        foreach (var rawLine in logLines)
        {
            if (rawLine is null)
                continue;

            var line = rawLine.Trim();
            var load = ModelLoadPattern.Match(line);
            if (load.Success && load.Groups[1].Value.StartsWith(VulkanPrefix, StringComparison.Ordinal))
            {
                hasVulkanLoad = true;
                if (int.TryParse(load.Groups[1].Value[VulkanPrefix.Length..], NumberStyles.None,
                        CultureInfo.InvariantCulture, out var index))
                    vulkanIndex = index;
            }

            var device = VulkanDevicePattern.Match(line);
            if (device.Success &&
                int.TryParse(device.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture,
                    out var deviceIndex))
            {
                deviceNames[deviceIndex] = DeviceNameOf(device.Groups[2].Value);
            }
        }

        if (!hasVulkanLoad)
            return new AccelerationInfo(false, string.Empty, threads);

        var name = deviceNames.TryGetValue(vulkanIndex, out var found) ? found : VulkanPrefix;
        return new AccelerationInfo(true, name, threads);
    }

    private static string DeviceNameOf(string rest)
    {
        var separator = rest.IndexOf(" | ", StringComparison.Ordinal);
        var name = (separator >= 0 ? rest[..separator] : rest).Trim();
        if (name.EndsWith(')'))
        {
            var parenthesis = name.LastIndexOf(" (", StringComparison.Ordinal);
            if (parenthesis > 0)
                name = name[..parenthesis].Trim();
        }

        return name;
    }
}
