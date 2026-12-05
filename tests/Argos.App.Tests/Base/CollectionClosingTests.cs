using System.Collections;
using System.Diagnostics;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.App.Tests.Browser;
using Argos.Core.Model;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.Tests.Base;

/// <summary>Cierre de colección sin esperar a los escritores (docs/tareas.md, tarea 13).</summary>
public class CollectionClosingTests
{
    [Fact]
    public async Task CloseCollection_WithBatchTaggingInsideTheLock_AbortsTheBatchAndFinishesQuickly()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        long id = services.Session!.Db.Catalog.GetPhotos().Single().Id;

        // Con 3 estrellas, repetir SetRating(3) recorre todo el lote para deshacerlo (pone 0).
        TaggingCommands.SetRating(services, new[] { id }, 3);

        var gated = new GatedIds(id);
        Task tagging = Task.Run(() => TaggingCommands.SetRating(services, gated, 3),
            TestContext.Current.CancellationToken);

        // El hilo ya está dentro del cerrojo, recorriendo el lote.
        Assert.True(gated.InsideBatch.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
            "El lote no llegó a empezar.");

        var stopwatch = Stopwatch.StartNew();
        Task closing = services.CloseCollectionAsync();   // fija IsClosing y espera el cerrojo
        gated.Continue.Set();                             // el bucle debe ver IsClosing y salir
        await closing;
        await tagging;
        stopwatch.Stop();

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(3),
            $"El cierre tardó {stopwatch.ElapsedMilliseconds} ms con un etiquetado por lotes en curso.");

        // El bucle salió antes de aplicar la escritura: la nota sigue en 3, no se deshizo.
        await services.OpenCollectionAsync(tmp.Root);
        Assert.Equal(3, services.Session!.Db.Catalog.GetPhoto(id)!.Rating);
        await services.CloseCollectionAsync();
    }

    [Fact]
    public async Task AfterClose_ViewModelsDoNotWriteToTheCollection()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();

        await services.CloseCollectionAsync();
        Assert.False(services.IsClosing);

        // Con la colección cerrada ninguna operación debe escribir ni lanzar.
        TaggingCommands.SetRating(services, ids, 5);
        TaggingCommands.SetPick(services, ids, Pick.Accepted);
        TaggingCommands.SetColor(services, ids, ColorLabel.Red);

        var info = new InfoPanelViewModel(services);
        info.Show(ids);
        info.SetRating(5);
        info.SetPick(Pick.Rejected);
        info.SetNote("no debe guardarse");

        // Se reabre: las fotos siguen sin cambios.
        await services.OpenCollectionAsync(tmp.Root);
        Assert.All(services.Session!.Db.Catalog.GetPhotos(), photo =>
        {
            Assert.Equal(0, photo.Rating);
            Assert.Equal(Pick.None, photo.Pick);
            Assert.Equal(ColorLabel.None, photo.Color);
        });
        await services.CloseCollectionAsync();
    }

    [Fact]
    public void WithoutSession_DatabaseHelperAndViewModels_DoNotWriteOrThrow()
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        Assert.Null(services.Session);

        // Sin sesión el ayudante no ejecuta la acción.
        bool ran = false;
        Assert.False(services.TryWithDatabase(_ => { ran = true; }));
        Assert.False(ran);

        // El etiquetado y los ViewModels del navegador no escriben ni lanzan.
        TaggingCommands.SetRating(services, new long[] { 1, 2, 3 }, 5);
        TaggingCommands.SetPick(services, new long[] { 1 }, Pick.Accepted);
        TaggingCommands.SetColor(services, new long[] { 1 }, ColorLabel.Red);

        var filter = new FilterBarViewModel(services);
        filter.SearchText = "familia";
        Assert.Empty(filter.Suggestions);

        var info = new InfoPanelViewModel(services);
        info.Show(new long[] { 1, 2 });
        info.SetRating(5);
        info.SetNote("no debe guardarse");
    }

    /// <summary>
    /// Lista de identificadores que avisa cuando el bucle de lotes ya está dentro y espera a que la
    /// prueba cierre la colección antes de devolver el primer identificador.
    /// </summary>
    private sealed class GatedIds : IReadOnlyCollection<long>
    {
        private readonly long _id;

        public GatedIds(long id) => _id = id;

        public ManualResetEventSlim InsideBatch { get; } = new();

        public ManualResetEventSlim Continue { get; } = new();

        public int Count => 1;

        public IEnumerator<long> GetEnumerator() => Enumerate().GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        private IEnumerable<long> Enumerate()
        {
            InsideBatch.Set();
            Continue.Wait(TimeSpan.FromSeconds(10));
            yield return _id;
        }
    }
}
