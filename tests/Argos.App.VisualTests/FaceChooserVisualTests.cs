using System;
using System.Windows;
using System.Windows.Threading;
using Argos.App.People;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Selector «Cambiar retrato» (ventana modal, docs/diseno-grafico/tarea-57-ficha-persona.md): la rejilla de miniaturas de cara se compone y
/// se abre sin lanzar, cargando los recortes de `faces.db`.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class FaceChooserVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public FaceChooserVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task FaceChooser_WithFaces_ComposesWithoutThrowing()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        long personId = SeedFacesWithCrops(services);

        try
        {
            _host.Run(() =>
            {
                var view = new PersonDetailView(services, personId);
                var window = new Window
                {
                    Content = view,
                    Width = 900,
                    Height = 700,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                };
                window.Show();

                var viewModel = (PersonDetailViewModel)view.DataContext;
                bool loaded = StaPump.PumpUntil(_host.Dispatcher,
                    () => viewModel.FaceChoices.Count > 0, TimeSpan.FromSeconds(20));
                Assert.True(loaded, "La ficha no cargó las caras con recorte");

                // El selector es una ventana modal (tarea 57): se muestra sin modo modal para no
                // bloquear el hilo de la prueba.
                var dialog = new PortraitDialog(viewModel) { ShowActivated = false, ShowInTaskbar = false };
                dialog.Show();
                dialog.UpdateLayout();
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                Assert.NotEmpty(viewModel.FaceChoices);
                Assert.Contains(viewModel.FaceChoices, choice => choice.IsCurrent);

                dialog.Close();
                window.Close();
            });
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private static long SeedFacesWithCrops(AppServices services)
    {
        Catalog catalog = services.Session!.Db.Catalog;
        long personId = catalog.CreatePerson("Ana");
        foreach (Photo photo in catalog.GetPhotos())
        {
            long faceId = catalog.InsertFace(new NewFace(photo.Id, new NormRect(0.1, 0.1, 0.2, 0.2),
                personId, FaceState.Confirmed, FaceSource.Manual, 0.9));
            services.Session.FaceCrops.Put(faceId, SyntheticJpeg.Encode(20, 20));
        }

        return personId;
    }
}
