using System.IO;
using System.Text.Json;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Metadata;
using Argos.Core.Settings;

namespace Argos.App.Tests.Shell;

/// <summary>Ayudas de las pruebas de metadatos: host con ExifTool falso y estados de la cola.</summary>
internal static class MetadataTestSupport
{
    public static AppServices Create(TempCollection tmp, IExifTool? exifTool, bool disableDiscovery = false,
        IDialogService? dialogs = null)
    {
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs ?? new FakeDialogService());
        services.MetadataHostFactory = session => new MetadataSyncHost(session, exifTool,
            delay: (_, _) => Task.CompletedTask)
        {
            Debounce = TimeSpan.Zero,
            DisableExifToolDiscovery = disableDiscovery && exifTool is null,
        };
        return services;
    }

    public static async Task<AppServices> OpenAsync(TempCollection tmp, IExifTool? exifTool,
        bool disableDiscovery = false, IDialogService? dialogs = null)
    {
        AppServices services = Create(tmp, exifTool, disableDiscovery, dialogs);
        await services.OpenCollectionAsync(tmp.Root);
        return services;
    }

    public static long DirtyCount(CollectionSession session)
    {
        using var cmd = session.Db.Catalog.Connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM metadata_dirty;";
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
}

/// <summary>ExifTool falso: apunta las órdenes, crea los respaldos y responde al GPS sin lat/lon.</summary>
internal sealed class FakeMetadataExifTool : IExifTool
{
    private readonly object _lock = new();

    public List<IReadOnlyList<string>> Calls { get; } = new();

    /// <summary>Si se fija, cada escritura en el original espera a que se complete esta señal.</summary>
    public TaskCompletionSource? HoldWrites { get; set; }

    /// <summary>Se completa al empezar la primera escritura en un original.</summary>
    public TaskCompletionSource WriteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Alguna escritura en un original recibió un token cancelado.</summary>
    public bool WriteCancelled { get; private set; }

    public async Task<string> ExecuteAsync(IReadOnlyList<string> args, CancellationToken ct)
    {
        lock (_lock)
            Calls.Add(args.ToArray());

        if (HoldWrites is not null && args.Contains("-overwrite_original_in_place"))
        {
            WriteStarted.TrySetResult();
            await HoldWrites.Task.ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                WriteCancelled = true;
        }

        return Respond(args);
    }

    private static string Respond(IReadOnlyList<string> args)
    {
        if (args.Contains("-json"))
        {
            string[] paths = args.Where(arg => arg.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)).ToArray();
            return JsonSerializer.Serialize(paths.Select(path => new Dictionary<string, object>
            {
                ["SourceFile"] = path,
                ["FileName"] = Path.GetFileName(path),
            }));
        }

        int output = IndexOf(args, "-o");
        if (output >= 0 && output + 1 < args.Count)
        {
            string target = args[output + 1];
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, [1]);
        }

        return string.Empty;
    }

    private static int IndexOf(IReadOnlyList<string> args, string value)
    {
        for (int index = 0; index < args.Count; index++)
        {
            if (args[index] == value)
                return index;
        }

        return -1;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
