using System.IO;
using System.Threading;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Analysis;
using Argos.Core.Engine;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Faces;

/// <summary>Tarea 111: al aparecer fotos nuevas se buscan las caras de esas fotos, si el ajuste está activo.</summary>
public class AutoDetectFacesTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task ScanWithSettingOn_AnalyzesOnlyTheNewPhotos()
    {
        using var tmp = new TempCollection();
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/1.jpg");
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/2.jpg");

        var services = Services(tmp, autoDetectFaces: false);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);
        Assert.Empty(services.Session!.Db.Catalog.GetFaces(new FaceQuery()));

        FacesTestSupport.WriteTexturedJpeg(tmp, "A/3.jpg");
        services.UpdateSettings(s => s with { AutoDetectFaces = true });
        Assert.Null(services.CurrentJob);

        await services.RescanAsync().WaitAsync(Timeout);

        AnalysisJob job = Assert.IsType<AnalysisJob>(services.CurrentJob);
        Assert.True(SpinWait.SpinUntil(
                () => job.State is JobState.Completed or JobState.Failed or JobState.Cancelled,
                Timeout),
            "la búsqueda automática de caras no terminó");
        Assert.Equal(JobState.Completed, job.State);
        Assert.Same(job, services.CurrentJob);

        long newPhoto = FacesTestSupport.PhotoId(services, "A/3.jpg");
        IReadOnlyList<Face> faces;
        lock (CatalogGate.Lock)
            faces = services.Session.Db.Catalog.GetFaces(new FaceQuery());
        Assert.NotEmpty(faces);
        Assert.All(faces, face => Assert.Equal(newPhoto, face.PhotoId));

        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    [Fact]
    public async Task ScanWithSettingOff_DoesNotAnalyze()
    {
        using var tmp = new TempCollection();
        FacesTestSupport.WriteTexturedJpeg(tmp, "A/1.jpg");

        var services = Services(tmp, autoDetectFaces: false);
        await services.OpenCollectionAsync(tmp.Root).WaitAsync(Timeout);

        FacesTestSupport.WriteTexturedJpeg(tmp, "A/2.jpg");
        Assert.Null(services.CurrentJob);
        await services.RescanAsync().WaitAsync(Timeout);

        Assert.Null(services.CurrentJob);
        Assert.Empty(services.Session!.Db.Catalog.GetFaces(new FaceQuery()));
        await services.CloseCollectionAsync().WaitAsync(Timeout);
    }

    private static AppServices Services(TempCollection tmp, bool autoDetectFaces)
    {
        string engine = FacesTestSupport.RequireEngine();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService(),
            _ => new EngineClient(new EngineOptions(engine, Path.GetTempPath(), Fake: true)));
        services.UpdateSettings(s => s with { AutoDetectFaces = autoDetectFaces });
        services.IncrementalScanDelay = TimeSpan.Zero;
        services.ScanDelay = (_, _) => Task.CompletedTask;
        return services;
    }
}
