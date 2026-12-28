using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.AudioNotes;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>Doble clic en la miniatura de una nota de audio: su foto en Carpetas.</summary>
[Collection(VisualTestCollection.Name)]
public class AudioNotesThumbnailTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido.</summary>
    public AudioNotesThumbnailTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task DoubleClickOnTheThumbnail_OpensThePhotoInFolders_AndSingleClickOnlySelects()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);
        var catalog = services.Session!.Db.Catalog;
        long photoId = catalog.GetPhotos().Single().Id;
        catalog.AddRecording(photoId, "nota.mp3", 5_000, 1_000);

        try
        {
            _host.Run(() =>
            {
                var view = new AudioNotesView(services);
                var window = new Window
                {
                    Content = view,
                    Width = 1100,
                    Height = 600,
                    ShowInTaskbar = false,
                    WindowStyle = WindowStyle.None,
                    ShowActivated = false,
                    Left = -20_000,
                    Top = -20_000,
                };
                window.Show();
                try
                {
                    AsyncImage? thumbnail = null;
                    StaPump.PumpUntil(_host.Dispatcher, () =>
                    {
                        window.UpdateLayout();
                        thumbnail = FindThumbnail(view);
                        return thumbnail is not null;
                    }, TimeSpan.FromSeconds(20));
                    Assert.NotNull(thumbnail);

                    Click(thumbnail!, clickCount: 1);
                    Assert.Equal(photoId, view.ViewModel.SelectedRow?.PhotoId);
                    Assert.False(services.Navigation.HasPendingBrowser);

                    // El doble clic en el resto de la fila sigue reproduciendo: no salta a Carpetas.
                    var row = (UIElement)VisualTreeHelper.GetParent(VisualTreeHelper.GetParent(thumbnail!));
                    Click(row, clickCount: 2);
                    Assert.False(services.Navigation.HasPendingBrowser);

                    Click(thumbnail!, clickCount: 2);
                    BrowserNavigation? request = services.Navigation.TakePendingBrowser();
                    Assert.Equal(photoId, request?.SelectPhotoId);
                    Assert.Equal("A", request?.Filter.FolderRelPath);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            _host.Run(() => services.CloseCollection());
        }
    }

    /// <summary>La miniatura de la fila es el AsyncImage que cuelga de un borde con la nota en Tag.</summary>
    private static AsyncImage? FindThumbnail(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is AsyncImage image && VisualTreeHelper.GetParent(image) is Border { Tag: AudioNoteListItem })
                return image;
            if (FindThumbnail(child) is { } found)
                return found;
        }

        return null;
    }

    private static void Click(UIElement target, int clickCount)
    {
        var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            // Como el ratón real: MouseDown sube por el árbol y WPF saca de él MouseLeftButtonDown en cada
            // elemento; este último, lanzado a mano, no saldría de la miniatura.
            RoutedEvent = Mouse.MouseDownEvent,
        };
        // WPF no deja fijar ClickCount desde fuera: su asignador es interno.
        typeof(MouseButtonEventArgs).GetProperty(nameof(MouseButtonEventArgs.ClickCount))!
            .GetSetMethod(nonPublic: true)!.Invoke(args, new object[] { clickCount });
        target.RaiseEvent(args);
    }
}
