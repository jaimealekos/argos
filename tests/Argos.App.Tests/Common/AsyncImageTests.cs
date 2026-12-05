using System.Threading;
using System.Windows;
using Argos.App.Common;
using Argos.App.Tests.Base;
using Argos.Core.Collections;
using Argos.Core.Scanning;
using Xunit;

namespace Argos.App.Tests.Common;

/// <summary>
/// Al reciclarse una celda, la imagen cancela su petición; si vuelve a cargarse sin imagen,
/// la pide otra vez.
/// </summary>
public class AsyncImageTests
{
    [Fact]
    public async Task AsyncImage_UnloadedAndReloadedWithoutImage_RequestsAgain()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");

        using var session = CollectionSession.Open(tmp.Root);
        await new CollectionScanner(session).ScanAsync(null, CancellationToken.None);
        long photoId = session.Db.Catalog.GetPhotos().Single().Id;

        bool loadedFirst = false;
        bool loadedAgain = false;
        StaPump.Run(dispatcher =>
        {
            using var loader = new Argos.App.Shell.ThumbnailLoader(session);
            var image = new AsyncImage { PhotoId = photoId, Loader = loader };
            loadedFirst = StaPump.PumpUntil(dispatcher, () => image.Source is not null,
                TimeSpan.FromSeconds(20));

            // Celda virtualizada: se descarga y se pierde la imagen; al volver debe pedirla otra vez.
            image.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            loader.Invalidate(new[] { photoId });
            image.Source = null;
            image.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));

            loadedAgain = StaPump.PumpUntil(dispatcher, () => image.Source is not null,
                TimeSpan.FromSeconds(20));
        }, TimeSpan.FromSeconds(30));

        Assert.True(loadedFirst, "La primera carga no llegó.");
        Assert.True(loadedAgain, "Tras descargarse y volver a cargarse, la imagen quedó vacía.");
    }
}
