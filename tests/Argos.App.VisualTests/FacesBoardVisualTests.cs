using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Faces;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 15: la tarjeta de la mesa de caras enlazaba `ProgressBar.Value` (TwoWay por defecto) con
/// `BoardFaceItem.Score` de solo lectura, así que abrir la pestaña Caras lanzaba un
/// XamlParseException por cada cara. Esta prueba compone la vista con un ViewModel de varias caras
/// y comprueba que se generan todas sus tarjetas sin lanzar.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class FacesBoardVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public FacesBoardVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public void FacesView_WithSeveralFaces_RealizesEveryCard()
    {
        _host.Run(() =>
        {
            using var tmp = new TempCollection();
            var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
            var view = new FacesView(services);
            var faces = new[]
            {
                new BoardFaceItem(faceId: 1, photoId: 1, score: 0.87),
                new BoardFaceItem(faceId: 2, photoId: 1, score: 0.50),
                new BoardFaceItem(faceId: 3, photoId: 2, score: null),
            };
            view.DataContext = new BoardViewModel(faces);

            var window = new Window
            {
                Content = view,
                Width = 900,
                Height = 600,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                ShowActivated = false,
            };
            window.Show();
            window.UpdateLayout();
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

            FaceGridPanel? panel = FindDescendant<FaceGridPanel>(view);
            Assert.NotNull(panel);
            Assert.Equal(faces.Length, VisualTreeHelper.GetChildrenCount(panel!));

            window.Close();
        });
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T typed)
                return typed;
            if (FindDescendant<T>(child) is { } found)
                return found;
        }

        return null;
    }

    /// <summary>ViewModel mínimo: solo las caras que consume la rejilla de la mesa.</summary>
    private sealed class BoardViewModel
    {
        public BoardViewModel(IReadOnlyList<BoardFaceItem> faces) => Faces = faces;

        public IReadOnlyList<BoardFaceItem> Faces { get; }
    }
}
