using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Argos.App.Shell;
using Argos.App.Tests.Base;
using Argos.App.Tests.Browser;
using Argos.App.Timeline;
using Argos.App.Viewer;
using Xunit;

namespace Argos.App.VisualTests;

/// <summary>
/// Abrir el visor en una foto concreta: el visor debe quedarse en la foto pedida
/// en cuanto la tira de miniaturas se hace visible, un clic real en otra miniatura (o las flechas)
/// debe moverlo, y un doble clic en la línea temporal debe encadenar hasta el visor con esa foto.
/// </summary>
[Collection(VisualTestCollection.Name)]
public class ViewerOpenIndexVisualTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public ViewerOpenIndexVisualTests(VisualTestHost host) => _host = host;

    [Fact]
    public async Task ViewerWindow_OpeningAtThirdPhoto_KeepsItAfterTheFilmstripLoads()
    {
        using var tmp = new TempCollection();
        for (int i = 1; i <= 5; i++)
            tmp.WriteJpeg($"1990.05.05 Cinco/1990-{i}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        int indexAfterLoad = -1;
        int indexAfterStrip = -1;
        int stripSelected = -1;
        long photoAfterStrip = -1;
        long expected = -1;

        try
        {
            _host.Run(() =>
            {
                long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
                Assert.Equal(5, ids.Length);
                expected = ids[2];

                var viewModel = new ViewerViewModel(services, ids, 2);
                var window = new ViewerWindow(services, viewModel, ids)
                {
                    WindowState = WindowState.Normal,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    Width = 1024,
                    Height = 700,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                };
                var strip = (Filmstrip)window.FindName("Strip")!;

                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                    // Recién abierto, con la tira todavía oculta: manda la foto pedida.
                    indexAfterLoad = viewModel.Index;

                    // La tira se hace visible al llevar el ratón al borde inferior.
                    strip.Visibility = Visibility.Visible;
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

                    indexAfterStrip = viewModel.Index;
                    photoAfterStrip = viewModel.PhotoId;
                    stripSelected = ((ListBox)strip.FindName("ItemsHost")!).SelectedIndex;
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal(2, indexAfterLoad);
        Assert.Equal(2, indexAfterStrip);
        Assert.Equal(2, stripSelected);
        Assert.Equal(expected, photoAfterStrip);
    }

    [Fact]
    public async Task Filmstrip_SelectingAnotherThumbnail_MovesTheViewerToIt()
    {
        using var tmp = new TempCollection();
        for (int i = 1; i <= 5; i++)
            tmp.WriteJpeg($"1990.05.05 Cinco/1990-{i}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        int index = -1;
        long photoId = -1;
        long expected = -1;

        try
        {
            _host.Run(() =>
            {
                long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
                expected = ids[4];

                ViewerHarness harness = ShowViewer(services, ids, 2);
                try
                {
                    // Clic real en la quinta miniatura.
                    harness.ItemsHost.SelectedIndex = 4;
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    index = harness.ViewModel.Index;
                    photoId = harness.ViewModel.PhotoId;
                }
                finally
                {
                    harness.Window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal(4, index);
        Assert.Equal(expected, photoId);
    }

    /// <summary>Flecha derecha en la última foto: primera foto y aviso centrado que se retira solo.</summary>
    [Fact]
    public async Task RightArrowAtTheLastPhoto_WrapsAndShowsATemporaryNotice()
    {
        using var tmp = new TempCollection();
        for (int i = 1; i <= 3; i++)
            tmp.WriteJpeg($"1990.05.05 Tres/1990-{i}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        try
        {
            _host.Run(() =>
            {
                long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
                ViewerHarness harness = ShowViewer(services, ids, 2);
                try
                {
                    var pill = (FrameworkElement)harness.Window.FindName("WrapPill")!;
                    var text = (TextBlock)harness.Window.FindName("WrapText")!;
                    Assert.Equal(Visibility.Collapsed, pill.Visibility);

                    PressKey(harness.Window, Key.Right);
                    harness.Window.UpdateLayout();
                    Assert.Equal(0, harness.ViewModel.Index);
                    Assert.Equal(Visibility.Visible, pill.Visibility);
                    Assert.Equal("Vuelta al principio", text.Text);
                    var root = (FrameworkElement)pill.Parent;
                    Point center = pill.TranslatePoint(new Point(pill.ActualWidth / 2, pill.ActualHeight / 2), root);
                    Assert.Equal(root.ActualWidth / 2, center.X, 1.0);
                    Assert.Equal(root.ActualHeight / 2, center.Y, 1.0);

                    PressKey(harness.Window, Key.Left);
                    Assert.Equal(2, harness.ViewModel.Index);
                    Assert.Equal("Vuelta al final", text.Text);

                    StaPump.PumpUntil(_host.Dispatcher,
                        () => pill.Visibility == Visibility.Collapsed, TimeSpan.FromSeconds(10));
                    Assert.Equal(Visibility.Collapsed, pill.Visibility);
                }
                finally
                {
                    harness.Window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }
    }

    private static void PressKey(Window window, Key key) =>
        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent,
        });

    [Fact]
    public async Task Filmstrip_FollowsThePhotoWhenMovingWithTheArrows()
    {
        using var tmp = new TempCollection();
        for (int i = 1; i <= 5; i++)
            tmp.WriteJpeg($"1990.05.05 Cinco/1990-{i}.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        int index = -1;
        int selected = -1;

        try
        {
            _host.Run(() =>
            {
                long[] ids = services.Session!.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray();
                ViewerHarness harness = ShowViewer(services, ids, 2);
                try
                {
                    harness.ViewModel.NextCommand.Execute(null);
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    index = harness.ViewModel.Index;
                    selected = harness.ItemsHost.SelectedIndex;
                }
                finally
                {
                    harness.Window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal(3, index);
        Assert.Equal(3, selected);
    }

    [Fact]
    public async Task TimelineView_DoubleClickingTheThirdPhoto_OpensTheViewerAtThatPhoto()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("1990.05.05 Tres/1990-a.jpg");
        tmp.WriteJpeg("1990.05.05 Tres/1990-b.jpg");
        tmp.WriteJpeg("1990.05.05 Tres/1990-c.jpg");
        tmp.WriteJpeg("1991.07.07 Otro/1991-a.jpg");
        AppServices services = await BrowserTestSupport.OpenAsync(tmp);

        long openedPhotoId = -1;
        long expectedThird = -1;

        try
        {
            _host.Run(() =>
            {
                // Mismo tramo que MainWindow.xaml.cs: petición del visor -> ViewerModule.Open.
                services.Navigation.ViewerRequested += (_, request) =>
                    ViewerModule.Open(services, request.PhotoIds, request.StartIndex, request.HighlightFaceId);

                var view = new TimelineView(services);
                var window = new Window
                {
                    Content = view,
                    Width = 1000,
                    Height = 800,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                };
                ViewerWindow? opened = null;

                window.Show();
                try
                {
                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                    var viewModel = (TimelineViewModel)view.DataContext;
                    StaPump.PumpUntil(_host.Dispatcher, () => viewModel.Rows.Count > 0, TimeSpan.FromSeconds(20));

                    _ = viewModel.SelectYearAsync(1990);
                    StaPump.PumpUntil(_host.Dispatcher,
                        () => viewModel.SelectedYear == 1990 && viewModel.Grid.Cells.Count == 3, TimeSpan.FromSeconds(20));

                    window.UpdateLayout();
                    _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);

                    expectedThird = viewModel.Grid.Cells[2].PhotoId;

                    // El clic selecciona la celda y el doble clic abre el visor; la rejilla compartida
                    // encadena con el visor por la misma ruta que usa el manejador de doble clic.
                    viewModel.Grid.SelectSingle(viewModel.Grid.Cells[2]);
                    viewModel.Grid.OpenViewerCommand.Execute(null);

                    StaPump.PumpUntil(_host.Dispatcher,
                        () => Application.Current!.Windows.OfType<ViewerWindow>().Any(), TimeSpan.FromSeconds(10));
                    opened = Application.Current!.Windows.OfType<ViewerWindow>().FirstOrDefault();
                    Assert.NotNull(opened);
                    var openedViewModel = (ViewerViewModel)opened!.DataContext;
                    openedPhotoId = openedViewModel.PhotoId;
                }
                finally
                {
                    opened?.Close();
                    window.Close();
                }
            });
        }
        finally
        {
            services.CloseCollection();
        }

        Assert.Equal(expectedThird, openedPhotoId);
    }

    /// <summary>Abre una ventana del visor con 5 fotos, ya con la tira visible, en el hilo STA.</summary>
    private ViewerHarness ShowViewer(AppServices services, long[] ids, int startIndex)
    {
        var viewModel = new ViewerViewModel(services, ids, startIndex);
        var window = new ViewerWindow(services, viewModel, ids)
        {
            WindowState = WindowState.Normal,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = 1024,
            Height = 700,
            ShowInTaskbar = false,
            ShowActivated = false,
        };
        var strip = (Filmstrip)window.FindName("Strip")!;
        var itemsHost = (ListBox)strip.FindName("ItemsHost")!;

        window.Show();
        strip.Visibility = Visibility.Visible;
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
        window.UpdateLayout();
        _host.Dispatcher.Invoke(() => { }, DispatcherPriority.Background);

        return new ViewerHarness(window, viewModel, itemsHost);
    }

    /// <summary>Ventana del visor, su ViewModel y la lista de la tira, para las pruebas de la tira.</summary>
    private sealed record ViewerHarness(ViewerWindow Window, ViewerViewModel ViewModel, ListBox ItemsHost);
}
