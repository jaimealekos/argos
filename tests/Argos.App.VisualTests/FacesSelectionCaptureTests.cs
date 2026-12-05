using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Faces;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.Core.Settings;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 88: captura fuera de pantalla de la mesa de caras con dos caras seleccionadas, en tema
/// oscuro y claro (tests/Argos.App.VisualTests/out/faces-selection-*.png), para revisar a ojo que
/// la selección (aro de 4 px, insignia y atenuado del resto) se distingue de un vistazo.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class FacesSelectionCaptureTests
{
    private const int FaceCount = 8;
    private const int CropSide = 160;
    private static readonly TimeSpan AnimationSettle = TimeSpan.FromMilliseconds(500);

    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public FacesSelectionCaptureTests(VisualTestHost host) => _host = host;

    [Fact]
    public void FacesBoard_WithTwoSelected_IsCapturedInBothThemes()
    {
        var saved = new List<string>();
        _host.Run(() =>
        {
            ResourceDictionary dark = _host.App.Resources.MergedDictionaries[0];
            try
            {
                saved.Add(Capture("faces-selection-dark.png"));
                _host.App.Resources.MergedDictionaries[0] = new ResourceDictionary
                {
                    Source = new Uri("pack://application:,,,/Argos;component/Theme/Colors.Light.xaml", UriKind.Absolute),
                };
                _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                saved.Add(Capture("faces-selection-light.png"));
            }
            finally
            {
                _host.App.Resources.MergedDictionaries[0] = dark;
            }
        });

        Assert.Equal(2, saved.Count);
        Assert.All(saved, path => Assert.True(new FileInfo(path).Length > 0));
    }

    private string Capture(string fileName)
    {
        using var tmp = new TempCollection();
        var services = new AppServices(new AppSettingsStore(tmp.SettingsPath), new FakeDialogService());
        var view = new FacesView(services);
        var faces = new List<BoardFaceItem>();
        for (int index = 0; index < FaceCount; index++)
        {
            var face = new BoardFaceItem(faceId: index + 1, photoId: index + 1, score: 0.9 - index * 0.05)
            {
                Crop = SyntheticCrop(index),
            };
            faces.Add(face);
        }
        view.DataContext = new BoardViewModel(faces);

        var window = new Window
        {
            Content = view,
            Width = 1100,
            Height = 520,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.None,
            ShowActivated = false,
            Left = -10000,
            Top = -10000,
        };
        window.Show();
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

        faces[1].IsSelected = true;
        faces[4].IsSelected = true;
        Pump(AnimationSettle);

        string path = Save(view, fileName);
        window.Close();
        return path;
    }

    private void Pump(TimeSpan duration)
    {
        DateTime until = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < until)
        {
            _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            Thread.Sleep(15);
        }
    }

    /// <summary>Recorte de prueba: degradado cálido distinto por cara, parecido a un tono de piel.</summary>
    private static BitmapSource SyntheticCrop(int index)
    {
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            var brush = new LinearGradientBrush(
                Color.FromRgb((byte)(200 - index * 8), (byte)(150 - index * 6), (byte)(120 - index * 5)),
                Color.FromRgb((byte)(90 + index * 5), (byte)(60 + index * 4), (byte)(45 + index * 3)),
                45);
            context.DrawRectangle(brush, null, new Rect(0, 0, CropSide, CropSide));
            context.DrawEllipse(new SolidColorBrush(Color.FromRgb(230, 190, 160)), null,
                new Point(CropSide / 2.0, CropSide / 2.0), CropSide * 0.3, CropSide * 0.38);
        }

        var bitmap = new RenderTargetBitmap(CropSide, CropSide, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    private static string Save(FrameworkElement visual, string fileName)
    {
        string directory = Path.Combine(RepositoryRoot(), "tests", "Argos.App.VisualTests", "out");
        Directory.CreateDirectory(directory);

        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(visual.ActualWidth), (int)Math.Ceiling(visual.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        string path = Path.Combine(directory, fileName);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
        return path;
    }

    private static string RepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "build.ps1")))
            directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException(
            "No encuentro la raíz del repositorio (build.ps1) desde la carpeta de las pruebas.");
    }

    /// <summary>ViewModel mínimo: las caras y si hay alguna seleccionada.</summary>
    private sealed class BoardViewModel
    {
        public BoardViewModel(IReadOnlyList<BoardFaceItem> faces) => Faces = faces;

        public IReadOnlyList<BoardFaceItem> Faces { get; }

        public bool HasSelection => true;
    }
}
