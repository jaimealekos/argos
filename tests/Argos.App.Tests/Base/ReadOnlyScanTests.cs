using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

/// <summary>Tarea 115: una colección en solo lectura por ajuste se escanea y pregunta antes de añadir.</summary>
public class ReadOnlyScanTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task NewFileInReadOnlyCollection_AsksAndAddsOnlyAfterConfirming()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        await ScanWritableAsync(tmp);
        tmp.WriteJpeg("A/2.jpg");

        var dialogs = new FakeDialogService { ConfirmResult = true };
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await services.ScanTask.WaitAsync(Timeout);

        (string Title, string Message, string ConfirmText, string CancelText, bool Danger) confirm =
            Assert.Single(dialogs.Confirms);
        Assert.Equal("Novedades en «Buena»", confirm.Title);
        Assert.Equal("Añadir", confirm.ConfirmText);
        Assert.Equal("Ahora no", confirm.CancelText);
        Assert.Contains("1 foto nueva", confirm.Message);
        Assert.Contains("Solo se actualiza el catálogo de Argos (_argos); las fotos no se tocan.", confirm.Message);

        Assert.True(services.Session!.ReadOnly);
        Assert.Equal(2, services.Session.Db.Catalog.CountPhotos());
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task NewFileInReadOnlyCollection_NowNoChangesAnything()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        await ScanWritableAsync(tmp);
        tmp.WriteJpeg("A/2.jpg");

        var dialogs = new FakeDialogService { ConfirmResult = false };
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await services.ScanTask.WaitAsync(Timeout);

        Assert.Single(dialogs.Confirms);
        Assert.True(services.Session!.ReadOnly);
        Assert.Equal(1, services.Session.Db.Catalog.CountPhotos());
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task ReadOnlyCollectionWithoutChanges_DoesNotAsk()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        await ScanWritableAsync(tmp);

        var dialogs = new FakeDialogService();
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await services.ScanTask.WaitAsync(Timeout);

        Assert.Empty(dialogs.Confirms);
        Assert.Equal(1, services.Session!.Db.Catalog.CountPhotos());
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task TemporarySessionCannotOpen_ShowsClearErrorAndChangesNothing()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        await ScanWritableAsync(tmp);
        tmp.WriteJpeg("A/2.jpg");
        WriteForeignLock(tmp);

        var dialogs = new FakeDialogService { ConfirmResult = true };
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await services.ScanTask.WaitAsync(Timeout);

        Assert.Contains(dialogs.Errors, error =>
            error.Title == "No puedo actualizar la colección" &&
            error.Message.Contains("para escribir", StringComparison.Ordinal) &&
            error.Message.Contains("OTRO-EQUIPO", StringComparison.Ordinal));
        Assert.Equal(1, services.Session!.Db.Catalog.CountPhotos());
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task ClosingWhileAsking_CancelsWithoutChangingTheCatalog()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        await ScanWritableAsync(tmp);
        tmp.WriteJpeg("A/2.jpg");

        using var asking = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var dialogs = new FakeDialogService
        {
            ConfirmResult = true,
            BeforeConfirm = () =>
            {
                asking.Set();
                release.Wait(Timeout);
            },
        };
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        Assert.True(asking.Wait(Timeout), "no se llegó a preguntar");

        Task closing = services.CloseCollectionAsync();
        release.Set();
        await closing.WaitAsync(Timeout);

        Assert.Single(dialogs.Confirms);
        Assert.Empty(dialogs.Errors);
        using CollectionSession check = CollectionSession.Open(tmp.Root);
        Assert.Equal(1, check.Db.Catalog.CountPhotos());
    }

    [Fact]
    public async Task MessageUsesPluralFormsAndOmitsZeroParts()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        await ScanWritableAsync(tmp);
        tmp.WriteJpeg("A/1.jpg", width: 50);
        File.SetLastWriteTimeUtc(tmp.PathOf("A/1.jpg"), DateTime.UtcNow.AddSeconds(5));
        tmp.WriteJpeg("A/3.jpg");
        tmp.WriteJpeg("A/4.jpg");

        var dialogs = new FakeDialogService { ConfirmResult = false };
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await services.ScanTask.WaitAsync(Timeout);

        (string Title, string Message, string ConfirmText, string CancelText, bool Danger) confirm =
            Assert.Single(dialogs.Confirms);
        Assert.Equal("Hay 2 fotos nuevas y 1 cambiada. ¿Las añado a la colección? Solo se actualiza " +
                     "el catálogo de Argos (_argos); las fotos no se tocan.", confirm.Message);
        Assert.DoesNotContain(" 0 ", confirm.Message);
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task UnreadableFile_DoesNotTriggerTheQuestion()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        await ScanWritableAsync(tmp);
        string corrupt = tmp.PathOf("A/mala.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(corrupt)!);
        File.WriteAllBytes(corrupt, Encoding.UTF8.GetBytes("esto no es un jpeg"));

        var dialogs = new FakeDialogService();
        var services = Services(tmp, dialogs);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        await services.ScanTask.WaitAsync(Timeout);

        Assert.Empty(dialogs.Confirms);
        Assert.Equal(1, services.Session!.Db.Catalog.CountPhotos());
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    private static void WriteForeignLock(TempCollection tmp)
    {
        Directory.CreateDirectory(tmp.ArgosDir);
        var lockInfo = new LockInfo("OTRO-EQUIPO", 4242, DateTime.UtcNow, DateTime.UtcNow);
        File.WriteAllText(Path.Combine(tmp.ArgosDir, "argos.lock"), JsonSerializer.Serialize(lockInfo));
    }

    private static async Task ScanWritableAsync(TempCollection tmp)
    {
        using CollectionSession session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
    }

    private static AppServices Services(TempCollection tmp, FakeDialogService dialogs)
    {
        string missingEngine = Path.Combine(tmp.Root, "sin-motor.exe");
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), dialogs,
            _ => new EngineClient(new EngineOptions(missingEngine, tmp.Root, Fake: true)));
        services.UpdateSettings(s => s with
        {
            Collections = new[] { new CollectionEntry(tmp.Root, "Buena", DateTime.UtcNow) { ReadOnly = true } },
            LastCollectionPath = tmp.Root,
            AutoDetectFaces = false,
        });
        services.IncrementalScanDelay = TimeSpan.Zero;
        services.ScanDelay = (_, _) => Task.CompletedTask;
        return services;
    }
}
