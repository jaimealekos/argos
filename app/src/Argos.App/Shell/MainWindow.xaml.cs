using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Argos.App.AudioNotes;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Faces;
using Argos.App.Home;
using Argos.App.People;
using Argos.App.Printing;
using Argos.App.Settings;
using Argos.App.Timeline;
using Argos.Core.Settings;

namespace Argos.App.Shell;

/// <summary>Ventana principal: barra superior, navegación entre pantallas, banda de solo lectura y barra de estado.</summary>
public partial class MainWindow : Window
{
    private static readonly int ShowWindowMessage = NativeMethods.RegisterWindowMessage("Argos.ShowWindow");
    private static readonly Size DefaultWindowSize = new(1440, 900);
    private static readonly Size DesignMinSize = new(760, 560);
    private const double DipsPerInch = 96;

    /// <summary>Marca de `Tabs.Tag` que deja las pestañas en iconos.</summary>
    private const string CompactTabs = "Compact";

    /// <summary>Ancho que conserva el buscador, con sus márgenes, antes de quitar nada de la barra.</summary>
    private const double SearchMinWidth = 200;

    private readonly BrandBox _brand = new();
    private ContentControl? _brandHost;
    private readonly AppServices _services;
    private bool _closingCollection;
    private bool _fullScreen;
    private WindowState _restoreState;
    private WindowStyle _restoreStyle;
    private ResizeMode _restoreResize;
    private readonly ShellViewModel _shell;
    private readonly HomeView _homeView;
    private readonly HomeViewModel _homeViewModel;
    private readonly ScreenHost _screens;
    private object? _screensSession;
    private string? _placementPath;
    private PhotoGridViewModel? _photoGrid;
    private PeopleViewModel? _peopleModel;

    /// <summary>Crea la ventana principal sobre el estado compartido y su ViewModel.</summary>
    public MainWindow(AppServices services, ShellViewModel shell)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));

        InitializeComponent();
        DataContext = shell;
        OpeningOverlay.DataContext = services.Opening;

        _screens = new ScreenHost(screen => ScreenRegistry.Create(screen, _services));
        ScreenRegion.Content = _screens.Panel;

        _homeViewModel = new HomeViewModel(services);
        _homeView = new HomeView { DataContext = _homeViewModel };
        HomeRegion.Content = _homeView;

        shell.PropertyChanged += OnShellPropertyChanged;
        shell.SettingsRequested += (_, _) => OpenSettings();
        shell.ShortcutsRequested += (_, _) => ShowShortcuts();
        shell.FocusSearchRequested += (_, _) =>
        {
            SearchBox.FocusInput();
            SearchBox.SelectAll();
        };
        services.SessionChanged += (_, _) => OnSessionChanged();
        services.ViewerPhotoChanged += (_, _) => _services.Interview.NotifyAvailabilityChanged();
        services.Navigation.ViewerRequested += (_, request) =>
            Argos.App.Viewer.ViewerModule.Open(services, request.PhotoIds, request.StartIndex,
                request.HighlightFaceId);

        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;

        UpdateThemeButton();
        UpdateTitle();
        UpdateScreen();
        UpdateCurrentPhotoProvider();
    }

    /// <summary>
    /// Al abrir o cerrar una colección se guarda la colocación de la anterior y se aplica la de la
    /// nueva. Inicio y el arranque siguen usando la colocación global.
    /// </summary>
    private void OnSessionChanged()
    {
        string? path = _services.Session?.RootPath;
        if (!string.Equals(_placementPath, path, StringComparison.OrdinalIgnoreCase))
        {
            // La pantalla completa no es una colocación: se sale antes de guardar, como al cerrar.
            if (_fullScreen)
                SetFullScreen(false);
            SavePlacementFor(_placementPath);
            _placementPath = path;
            ApplyPlacementForCurrent();
        }

        UpdateTitle();
        UpdateScreen();
        UpdateCurrentPhotoProvider();
    }

    /// <inheritdoc />
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
            NativeMethods.TryApplyBackdrop(source.Handle, IsDarkTheme());
        }

        ApplyPlacement(_services.Settings.Window);
    }

    /// <inheritdoc />
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_fullScreen)
            SetFullScreen(false);
        SavePlacement();

        // Con una colección abierta, la ventana se oculta al instante y se cierra de verdad cuando
        // termina la liberación en segundo plano: la interfaz no se queda congelada.
        if (_services.Session is not null && !_closingCollection)
        {
            e.Cancel = true;
            _closingCollection = true;
            Hide();
            _ = CloseWhenReleasedAsync();
        }
    }

    private async Task CloseWhenReleasedAsync()
    {
        try
        {
            await _services.CloseCollectionAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No se pudo cerrar la colección limpiamente: {ex.Message}");
        }

        Close();
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == ShowWindowMessage)
        {
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();
            handled = true;
        }

        return IntPtr.Zero;
    }

    private void OnShellPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Current))
            UpdateScreen();

        // Cambian lo que ocupan las pestañas; se mide cuando los enlaces ya lo han aplicado.
        if (e.PropertyName is nameof(ShellViewModel.CollectionName) or nameof(ShellViewModel.OrganizeMode)
            or nameof(ShellViewModel.HasAudioNotes) or nameof(ShellViewModel.IsNegativesCollection))
        {
            Dispatcher.BeginInvoke(FitTopBar, System.Windows.Threading.DispatcherPriority.Loaded);
        }
    }

    /// <summary>
    /// La pestaña «Personas» ya marcada vuelve a la lista cuando se está dentro de una ficha.
    /// El comando de navegación se ejecuta igualmente y no cambia de pantalla.
    /// </summary>
    private void OnPeopleTabClick(object sender, RoutedEventArgs e)
    {
        if (_shell.Current == Screen.People && _screens.View(Screen.People) is PeopleView people)
            people.ShowList();
    }

    private void UpdateScreen()
    {
        // Sin colección abierta no se monta ninguna pantalla de colección, aunque «Current» aún no
        // haya pasado a Inicio (al cerrar desde Negativos se pedía Carpetas sin sesión).
        bool home = _shell.Current == Screen.Home || _services.Session is null;
        HomeRegion.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        ScreenRegion.Visibility = home ? Visibility.Collapsed : Visibility.Visible;

        // Las vistas se conservan entre pestañas; solo se rehacen al cambiar de colección.
        if (!ReferenceEquals(_screensSession, _services.Session))
        {
            _screens.Reset();
            _screensSession = _services.Session;
        }

        if (home)
            _screens.Hide();
        else
            _screens.Show(_shell.Current);

        // La entrevista usa la selección de la rejilla solo en las pantallas que tienen una.
        _shell.ActiveGrid = _shell.Current switch
        {
            Screen.Browser when _screens.View(Screen.Browser)?.DataContext is BrowserViewModel browserView => browserView.Grid,
            Screen.Timeline when _screens.View(Screen.Timeline)?.DataContext is TimelineViewModel timelineView => timelineView.Grid,
            _ => null,
        };

        // La pantalla montada dice cómo capturar y restaurar su estado al ir Atrás/Adelante.
        _shell.RegisterSource(_shell.Current,
            _screens.View(_shell.Current)?.DataContext as INavigationStateSource);

        // La caja de búsqueda de la barra superior es la única de la aplicación: se enlaza al
        // filtro del navegador en Carpetas y al filtro de la lista en Notas de audio.
        SearchBox.DataContext = _shell.Current switch
        {
            Screen.Browser when _screens.View(Screen.Browser) is BrowserView browser => browser.Filter,
            Screen.AudioNotes when _screens.View(Screen.AudioNotes) is AudioNotesView notes => notes.ViewModel,
            _ => null,
        };

        SearchBox.Visibility = home ? Visibility.Hidden : Visibility.Visible;
        InterviewButton.Visibility = home ? Visibility.Collapsed : Visibility.Visible;

        Tabs.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        HomeBrandSlot.Visibility = home ? Visibility.Visible : Visibility.Collapsed;
        PlaceBrand(home);
        SelectTab(_shell.Current);
        FitTopBar();

        UpdateCurrentPhotoProvider();
    }

    private void SelectTab(Screen current)
    {
        TabBrowser.IsChecked = current == Screen.Browser;
        TabPeople.IsChecked = current == Screen.People;
        TabTimeline.IsChecked = current == Screen.Timeline;
        TabFaces.IsChecked = current == Screen.Faces;
        TabMap.IsChecked = current == Screen.Map;
        TabNegatives.IsChecked = current == Screen.Negatives;
        TabAudioNotes.IsChecked = current == Screen.AudioNotes;
    }

    private void OnTopBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            FitTopBar();
    }

    /// <summary>
    /// Ajusta la barra a su ancho: si no cabe, la impresión pasa a «Más acciones»; si aún no cabe,
    /// las pestañas se quedan en iconos.
    /// </summary>
    private void FitTopBar()
    {
        if (Tabs.Visibility != Visibility.Visible)
        {
            SetTopBar(printing: false, labels: true);
            return;
        }

        double available = TopBar.ActualWidth > 0 ? TopBar.ActualWidth : Width;
        SetTopBar(printing: true, labels: true);
        if (TopBarWidth() > available)
            SetTopBar(printing: false, labels: true);
        if (TopBarWidth() > available)
            SetTopBar(printing: false, labels: false);
    }

    private void SetTopBar(bool printing, bool labels)
    {
        PrepareButton.Visibility = PrintLogButton.Visibility = printing ? Visibility.Visible : Visibility.Collapsed;
        CollectionLabel.Visibility = labels ? Visibility.Visible : Visibility.Collapsed;
        Tabs.Tag = labels ? null : CompactTabs;
    }

    private double TopBarWidth()
    {
        var unlimited = new Size(double.PositiveInfinity, double.PositiveInfinity);
        // Sin invalidar por dentro, WPF devolvería el ancho de antes de poner o quitar los nombres.
        InvalidateMeasureTree(Tabs);
        Tabs.Measure(unlimited);
        Printing.Measure(unlimited);
        Actions.Measure(unlimited);
        return Tabs.DesiredSize.Width + Printing.DesiredSize.Width + SearchMinWidth + Actions.DesiredSize.Width;
    }

    private static void InvalidateMeasureTree(DependencyObject element)
    {
        (element as UIElement)?.InvalidateMeasure();
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
            InvalidateMeasureTree(System.Windows.Media.VisualTreeHelper.GetChild(element, i));
    }

    /// <summary>
    /// Coloca el letrero: en Inicio, en la barra; en las demás pantallas, arriba de su columna
    /// izquierda. Las que no tienen columna (lista de Personas, Mapa y Negativos) no lo llevan.
    /// </summary>
    private void PlaceBrand(bool home)
    {
        ContentControl? host = home
            ? HomeBrandSlot
            : _screens.View(_shell.Current) switch
            {
                BrowserView browser => browser.WorkspaceControl.BrandHost,
                TimelineView timeline => timeline.WorkspaceControl.BrandHost,
                PeopleView people => people.DetailView?.WorkspaceControl.BrandHost,
                FacesView faces => faces.BrandSlot,
                AudioNotesView notes => notes.BrandSlot,
                _ => null,
            };
        if (ReferenceEquals(host, _brandHost))
            return;

        if (_brandHost is not null)
            _brandHost.Content = null;
        if (host is not null)
        {
            _brand.ShowRule(!home);
            host.Content = _brand;
        }

        _brandHost = host;
    }

    /// <summary>
    /// La foto con el foco o la primera seleccionada de la pantalla activa, que se guarda al cerrar
    /// la colección. No todas las pantallas tienen rejilla.
    /// </summary>
    private void UpdateCurrentPhotoProvider()
    {
        PhotoGridViewModel? grid = _shell.Current switch
        {
            Screen.Browser when _screens.View(Screen.Browser)?.DataContext is BrowserViewModel browser =>
                browser.Grid,
            Screen.Timeline when _screens.View(Screen.Timeline)?.DataContext is TimelineViewModel timeline =>
                timeline.Grid,
            Screen.People when _screens.View(Screen.People) is PeopleView people => people.Detail?.Grid,
            _ => null,
        };

        // La ficha de persona abre o cierra la rejilla: la entrevista se enciende o apaga con ella.
        if (_screens.View(Screen.People)?.DataContext is PeopleViewModel peopleModel &&
            !ReferenceEquals(_peopleModel, peopleModel))
        {
            if (_peopleModel is not null)
                _peopleModel.DetailChanged -= OnPeopleDetailChanged;
            _peopleModel = peopleModel;
            _peopleModel.DetailChanged += OnPeopleDetailChanged;
        }

        if (!ReferenceEquals(_photoGrid, grid))
        {
            if (_photoGrid is not null)
                _photoGrid.SelectionChanged -= OnGridSelectionChanged;
            _photoGrid = grid;
            if (_photoGrid is not null)
                _photoGrid.SelectionChanged += OnGridSelectionChanged;
        }

        _services.CurrentPhotoProvider = grid is null
            ? null
            : () => grid.Current?.PhotoId
                ?? (grid.Selection.Count > 0 ? grid.Selection[0].PhotoId : null);

        // Misma señal que los botones de imprimir, sin duplicar la regla: la entrevista solo se
        // enciende donde hay una foto y, grabando, siempre se puede parar.
        _services.Interview.CanStartProvider = () => Argos.App.Memory.InterviewAvailability.CanStart(
            _shell.Current,
            _services.ViewerPhotoId is not null,
            _shell.Current == Screen.People && _screens.View(Screen.People) is PeopleView people && people.Detail is not null);
        _services.Interview.NotifyAvailabilityChanged();
        UpdatePrintButtons();
    }

    private void OnGridSelectionChanged(object? sender, EventArgs e) => UpdatePrintButtons();

    private void OnPeopleDetailChanged(object? sender, EventArgs e)
    {
        UpdateCurrentPhotoProvider();
        PlaceBrand(home: _shell.Current == Screen.Home || _services.Session is null);
    }

    /// <summary>Preparar e imprimir necesita una foto actual; sin ella el botón queda apagado.</summary>
    private void UpdatePrintButtons()
    {
        PrepareButton.IsEnabled = _services.CurrentPhotoProvider?.Invoke() is not null;
    }

    private async void OnPrepareClick(object sender, RoutedEventArgs e)
    {
        await PrintModule.OpenPrepareAsync(_services, this);
    }

    private void OnPrintLogClick(object sender, RoutedEventArgs e) =>
        PrintModule.OpenLog(_services, this);

    /// <summary>
    /// Clic en la barra de estado: la transcripción lleva a las notas pendientes; si falló, lo
    /// vuelve a intentar. El resto de estados no hacen nada.
    /// </summary>
    private void OnStatusClick(object sender, MouseButtonEventArgs e)
    {
        if (_shell.IsWhisperStatus)
        {
            OpenSettings(startInTranscription: true);
            e.Handled = true;
            return;
        }

        if (!_shell.IsTranscriptionStatus || _services.Transcription is not { } queue)
            return;

        if (queue.Current.LastError is not null)
        {
            queue.Start();
            return;
        }

        _services.Navigation.ToAudioNotes(new AudioNotesNavigation { PendingOnly = true });
        e.Handled = true;
    }

    private void UpdateTitle() =>
        Title = _services.Session is { } session ? $"Argos — {Path.GetFileName(session.RootPath)}" : "Argos";

    /// <summary>
    /// Atajos globales de la ventana. Ctrl+F funciona siempre; el resto no roban el teclado a las
    /// cajas de texto (ahí Ctrl+Z deshace lo escrito, no la edición de la foto).
    /// </summary>
    private void OnMainKeyDown(object sender, KeyEventArgs e)
    {
        bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        // Con Alt pulsado WPF deja la tecla real en e.SystemKey y e.Key queda en Key.System.
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (control && !alt && key == Key.F)
        {
            _shell.FocusSearchCommand.Execute(null);
            e.Handled = true;
            return;
        }

        // Ctrl+R empieza o para la grabación de la entrevista.
        if (control && !alt && !shift && key == Key.R)
        {
            _ = _services.Interview.ToggleAsync();
            e.Handled = true;
            return;
        }

        // Ctrl+P prepara e imprime y Ctrl+Mayús+P abre el registro.
        if (control && !alt && key == Key.P)
        {
            if (shift)
                PrintModule.OpenLog(_services, this);
            else
                _ = PrintModule.OpenPrepareAsync(_services, this);
            e.Handled = true;
            return;
        }

        // En Inicio, Alt+flecha mueve la tarjeta enfocada mientras dura el modo ordenar; si no hay
        // tarjeta que mover, Alt+flecha sigue siendo el historial de pantallas.
        if (alt && !control && (key == Key.Left || key == Key.Right) &&
            _homeView.HandleOrderingKey(e.Key, e.SystemKey, alt))
        {
            e.Handled = true;
            return;
        }

        // Historial: funciona en cualquier pantalla, también con el foco en una caja de texto.
        if (alt && !control && key == Key.Left)
        {
            if (_shell.GoBackCommand.CanExecute(null))
                _shell.GoBackCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (alt && !control && key == Key.Right)
        {
            if (_shell.GoForwardCommand.CanExecute(null))
                _shell.GoForwardCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (IsTextInputFocused())
            return;

        // En la mesa de Caras el deshacer lo lleva su propia vista (recarga la mesa): se deja pasar.
        if (control && !alt && e.Key == Key.Z && _shell.Current != Screen.Faces)
        {
            if (_shell.UndoCommand.CanExecute(null))
                _shell.UndoCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (control && !alt && e.Key == Key.Y && _shell.Current != Screen.Faces)
        {
            if (_shell.RedoCommand.CanExecute(null))
                _shell.RedoCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.F11)
        {
            SetFullScreen(!_fullScreen);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _fullScreen)
        {
            SetFullScreen(false);
            e.Handled = true;
        }
    }

    /// <summary>
    /// «?» abre la hoja de atajos: se mira el carácter producido (no la tecla, que cambia con cada
    /// distribución) y solo cuando el foco no está en una caja de texto.
    /// </summary>
    private void OnMainTextInput(object sender, TextCompositionEventArgs e)
    {
        if (e.Text == "?" && !IsTextInputFocused())
        {
            _shell.ShowShortcutsCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>Botones laterales del ratón: XButton1 atrás y XButton2 adelante, como un navegador.</summary>
    private void OnMainMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.XButton1)
        {
            if (_shell.GoBackCommand.CanExecute(null))
                _shell.GoBackCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2)
        {
            if (_shell.GoForwardCommand.CanExecute(null))
                _shell.GoForwardCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>El foco está en una caja de texto: los atajos globales no deben robarle la tecla.</summary>
    private static bool IsTextInputFocused() =>
        Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
            or PasswordBox
            or ComboBox { IsEditable: true };

    /// <summary>Entra o sale de pantalla completa (F11); Esc la abandona.</summary>
    private void SetFullScreen(bool fullScreen)
    {
        if (fullScreen == _fullScreen)
            return;

        if (fullScreen)
        {
            _restoreState = WindowState;
            _restoreStyle = WindowStyle;
            _restoreResize = ResizeMode;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _fullScreen = true;
        }
        else
        {
            WindowStyle = _restoreStyle;
            ResizeMode = _restoreResize;
            WindowState = _restoreState;
            _fullScreen = false;
        }
    }

    private bool IsDarkTheme() => _services.Settings.Theme == ThemeChoice.Dark
        || (_services.Settings.Theme == ThemeChoice.System && ThemeManager.SystemPrefersDark());

    /// <summary>Cambia entre noche y día; queda guardado como en Ajustes.</summary>
    private void OnThemeClick(object sender, RoutedEventArgs e)
    {
        ThemeChoice choice = IsDarkTheme() ? ThemeChoice.Light : ThemeChoice.Dark;
        _services.UpdateSettings(s => s with { Theme = choice });
        ThemeManager.Apply(Application.Current, choice);
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        UpdateThemeButton();
        NativeMethods.TryApplyBackdrop(new WindowInteropHelper(this).Handle, IsDarkTheme());
    }

    private void UpdateThemeButton()
    {
        bool dark = IsDarkTheme();
        string action = dark ? "Cambiar a modo día" : "Cambiar a modo noche";
        ThemeButton.Content = FindResource(dark ? "Argos.Glyph.Light" : "Argos.Glyph.Dark");
        ThemeButton.ToolTip = action;
        // En alto contraste mandan los colores de Windows y el botón no cambiaría nada.
        ThemeButton.IsEnabled = !SystemParameters.HighContrast;
        System.Windows.Automation.AutomationProperties.SetName(ThemeButton, action);
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        if (_services.Session is not null)
        {
            if (_shell.OrganizeMode)
            {
                menu.Items.Add(new MenuItem { Header = "Deshacer", InputGestureText = "Ctrl+Z", Command = _shell.UndoCommand });
                menu.Items.Add(new MenuItem { Header = "Rehacer", InputGestureText = "Ctrl+Y", Command = _shell.RedoCommand });
                menu.Items.Add(new Separator());
            }

            if (PrepareButton.Visibility != Visibility.Visible)
            {
                var prepare = new MenuItem { Header = "Preparar e imprimir…", InputGestureText = "Ctrl+P", IsEnabled = PrepareButton.IsEnabled };
                prepare.Click += OnPrepareClick;
                menu.Items.Add(prepare);
                var printLog = new MenuItem { Header = "Registro de impresión", InputGestureText = "Ctrl+Mayús+P" };
                printLog.Click += OnPrintLogClick;
                menu.Items.Add(printLog);
                menu.Items.Add(new Separator());
            }

            var export = new MenuItem { Header = "Exportar…" };
            export.Click += (_, _) => OpenExport();
            menu.Items.Add(export);

            var duplicates = new MenuItem { Header = "Buscar duplicados…" };
            duplicates.Click += (_, _) => Argos.App.Memory.MemoryModule.OpenDuplicates(_services);
            menu.Items.Add(duplicates);
            menu.Items.Add(new Separator());
        }

        var shortcuts = new MenuItem { Header = "Atajos de teclado", InputGestureText = "?" };
        shortcuts.Click += (_, _) => ShowShortcuts();
        menu.Items.Add(shortcuts);
        var about = new MenuItem { Header = "Acerca de Argos" };
        about.Click += (_, _) => new AboutWindow(this).ShowDialog();
        menu.Items.Add(about);

        ButtonMenu.Open(menu, (Button)sender);
    }

    private void OpenExport()
    {
        long[] ids = AllPhotoIds();
        if (ids.Length == 0)
            return;

        string title = _services.Session?.RootPath is { } root ? Path.GetFileName(root) : "Colección";
        Argos.App.Memory.MemoryModule.OpenExport(_services, ids, title);
    }

    private long[] AllPhotoIds() =>
        _services.TryWithDatabase(session => session.Db.Catalog.GetPhotos().Select(photo => photo.Id).ToArray())
        ?? Array.Empty<long>();

    private void OpenSettings(bool startInTranscription = false)
    {
        var viewModel = new SettingsViewModel(_services) { StartInTranscription = startInTranscription };
        var dialog = new SettingsDialog(viewModel) { Owner = this };
        dialog.ShowDialog();
    }

    private void ShowShortcuts()
    {
        const string text =
            "Navegar\n" +
            "  Ctrl+F    Buscar\n" +
            "  Ctrl+R    Grabar / parar la entrevista\n" +
            "  Ctrl+P    Preparar e imprimir\n" +
            "  Ctrl+Mayús+P  Registro de impresión\n" +
            "  Alt+←/→   Atrás / Adelante\n" +
            "  ?         Esta ayuda\n" +
            "  F11       Pantalla completa (Esc para salir)\n\n" +
            "Etiquetar (foto o selección)\n" +
            "  Ctrl+0…5  Estrellas\n" +
            "  Alt+0…3   Sin escoger, rechazada, pendiente, aceptada\n" +
            "  Ctrl+Alt+0…9  Color (0 ninguno, 1 rojo … 9 blanco)\n\n" +
            "Editar\n" +
            "  Ctrl+Z    Deshacer\n" +
            "  Ctrl+Y    Rehacer\n" +
            "  Ctrl+[    Girar a la izquierda\n" +
            "  Ctrl+]    Girar a la derecha\n\n" +
            "Rejilla\n" +
            "  Flechas   Mover el foco\n" +
            "  Inicio/Fin, RePág/AvPág  Primera, última, página\n" +
            "  Espacio   Seleccionar la foto del foco\n" +
            "  Ctrl+A    Seleccionar todo\n" +
            "  Intro     Abrir en el visor\n" +
            "  I o F9    Mostrar u ocultar la ficha\n\n" +
            "Visor\n" +
            "  ← / →     Foto anterior / siguiente\n" +
            "  Esc       Salir del visor\n" +
            "  Intro     Confirmar la cara; sin cara, salir\n" +
            "  F         Caras superpuestas\n" +
            "  N         Nombrar la cara seleccionada\n" +
            "  Supr      Borrar la cara seleccionada\n" +
            "  + / − / 0 Zoom\n\n" +
            "Caras\n" +
            "  Intro     Sí, es… (sugerencias) / Asignar a persona\n" +
            "  A         Asignar a persona (o crearla)\n" +
            "  Supr      Quitar del grupo\n" +
            "  I         Ignorar (sin selección, el grupo sin asignar entero)";

        var window = new ShortcutsWindow(text) { Owner = this };
        window.ShowDialog();
    }

    private void OnCollectionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button)
            return;

        var menu = new ContextMenu();

        // El menú solo elige: abrir o volver al inicio lo hace el ShellViewModel.
        foreach (CollectionEntry entry in _shell.Collections)
        {
            var item = new MenuItem { Header = entry.Name };
            string path = entry.Path;
            item.Click += async (_, _) => await _shell.OpenCollectionCommand.ExecuteAsync(path);
            menu.Items.Add(item);
        }

        if (menu.Items.Count > 0)
            menu.Items.Add(new Separator());

        var all = new MenuItem { Header = "Todas las colecciones…" };
        all.Click += async (_, _) => await _shell.GoHomeCommand.ExecuteAsync(null);
        menu.Items.Add(all);

        var add = new MenuItem { Header = "Añadir colección…" };
        add.Click += async (_, _) => await AddCollectionAsync();
        menu.Items.Add(add);

        ButtonMenu.Open(menu, button);
    }

    private async Task AddCollectionAsync() => await _homeViewModel.AddCommand.ExecuteAsync(null);

    private void ApplyPlacementForCurrent()
    {
        // Ajuste apagado: la ventana se queda como está al abrir o cerrar colecciones.
        if (!_services.Settings.RememberLayoutPerCollection)
            return;

        if (_services.Session is not { } session)
        {
            if (_services.Settings.Window is { } global)
                ApplyPlacement(global);
            return;
        }

        WindowPlacement? placement = _services.SettingsStore
            .FindCollection(_services.Settings, session.RootPath)?.View?.Window;
        if (placement is not null)
            ApplyPlacement(placement);
    }

    /// <summary>Aplica una colocación guardada, o la inicial si no hay ninguna o no es controlable.</summary>
    private void ApplyPlacement(WindowPlacement? placement)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero)
            return;

        if (placement is not null)
        {
            // Sin mínimo mientras se coloca: el que vale depende del monitor de destino.
            MinWidth = 0;
            MinHeight = 0;
            WindowState = WindowState.Normal;
            Left = placement.Left;
            Top = placement.Top;
            Width = placement.Width;
            Height = placement.Height;
        }

        uint dpi = NativeMethods.GetDpiForWindow(handle);
        FitToScreen(handle, keepIfControllable: placement is not null);

        // Al pasar a un monitor con otra escala, Windows redimensiona la ventana: se vuelve a medir.
        if (NativeMethods.GetDpiForWindow(handle) != dpi)
            FitToScreen(handle, keepIfControllable: placement is not null);

        // Se maximiza al final para que «Restaurar» también deje la ventana dentro.
        if (placement is { Maximized: true })
            WindowState = WindowState.Maximized;
    }

    /// <summary>Deja la ventana, en estado normal, dentro del área de trabajo.</summary>
    private void FitToScreen(IntPtr handle, bool keepIfControllable)
    {
        if (!NativeMethods.GetWindowRect(handle, out Rect bounds) ||
            !NativeMethods.GetMonitorInfo(NativeMethods.MonitorFromWindow(handle), out Rect workArea))
        {
            TracePlacementFailure("medir la ventana o su monitor");
            return;
        }

        double scale = NativeMethods.GetDpiForWindow(handle) / DipsPerInch;
        Size min = WindowFit.MinSize(DesignMinSize, workArea, scale);
        MinWidth = min.Width;
        MinHeight = min.Height;
        bounds.Width = Math.Max(bounds.Width, min.Width * scale);
        bounds.Height = Math.Max(bounds.Height, min.Height * scale);

        IntPtr buttonsMonitor = NativeMethods.MonitorFromRect(WindowFit.ButtonsArea(bounds, scale));
        Rect? buttonsArea = NativeMethods.GetMonitorInfo(buttonsMonitor, out Rect area) ? area : null;

        Rect target = keepIfControllable && WindowFit.IsControllable(bounds, workArea, buttonsArea, scale)
            ? bounds
            : WindowFit.Initial(workArea, DefaultWindowSize, scale);
        if (!NativeMethods.SetWindowPos(handle, target))
            TracePlacementFailure("colocar la ventana");
    }

    private static void TracePlacementFailure(string action) =>
        Trace.TraceWarning($"No se pudo {action} (error {Marshal.GetLastWin32Error()} de Windows); queda donde estaba.");

    private WindowPlacement CurrentPlacement()
    {
        Rect bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        return new WindowPlacement(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            WindowState == WindowState.Maximized);
    }

    private void SavePlacement()
    {
        WindowPlacement placement = CurrentPlacement();
        string? path = _services.Session?.RootPath;
        _services.UpdateSettings(s =>
        {
            AppSettings updated = s with { Window = placement };
            return path is null ? updated : SavePlacementFor(updated, path, placement);
        });
    }

    /// <summary>Guarda la colocación en la colección indicada, si el ajuste correspondiente está activo.</summary>
    private void SavePlacementFor(string? path)
    {
        if (path is null || !_services.Settings.RememberLayoutPerCollection)
            return;

        WindowPlacement placement = CurrentPlacement();
        _services.UpdateSettings(s => SavePlacementFor(s, path, placement));
    }

    private AppSettings SavePlacementFor(AppSettings settings, string path, WindowPlacement placement)
    {
        if (!settings.RememberLayoutPerCollection)
            return settings;

        CollectionEntry? entry = _services.SettingsStore.FindCollection(settings, path);
        CollectionView view = (entry?.View ?? new CollectionView()) with { Window = placement };
        return _services.SettingsStore.SetCollectionView(settings, path, view);
    }

    /// <summary>Hoja de atajos con el estilo, en lugar de un MessageBox del sistema.</summary>
    private sealed class ShortcutsWindow : Window
    {
        public ShortcutsWindow(string text)
        {
            Title = "Atajos de teclado";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = Application.Current?.TryFindResource("Argos.Brush.Card") as System.Windows.Media.Brush
                ?? System.Windows.Media.Brushes.White;

            var panel = new StackPanel { Margin = new Thickness(24) };

            var title = new TextBlock { Text = "Atajos de teclado" };
            if (Application.Current?.TryFindResource("Argos.Text.Subtitle") is Style titleStyle)
                title.Style = titleStyle;
            panel.Children.Add(title);

            var body = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            };
            panel.Children.Add(body);

            var close = new Button { Content = "Cerrar", MinWidth = 96, IsDefault = true, IsCancel = true };
            if (Application.Current?.TryFindResource("Argos.Button.Secondary") is Style closeStyle)
                close.Style = closeStyle;
            close.HorizontalAlignment = HorizontalAlignment.Right;
            close.Margin = new Thickness(0, 16, 0, 0);
            close.Click += (_, _) => Close();
            panel.Children.Add(close);

            Content = panel;
            Loaded += (_, _) => close.Focus();
        }
    }
}
