using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Argos.App.Home;
using Argos.Core.Collections;
using Microsoft.Win32;

namespace Argos.App.Shell;

/// <summary>Implementación WPF de los diálogos modales y del aviso no modal.</summary>
public sealed class DialogService : IDialogService
{
    private const double ConfirmWidth = 480;
    private const double DialogPadding = 24;
    private const double ButtonMinWidth = 96;
    private const double ButtonGap = 8;
    private const double ToastMargin = 24;
    private const double ToastMaxTextWidth = 420;
    private const int ToastSeconds = 5;

    private Window? _toast;
    private DispatcherTimer? _toastTimer;

    /// <inheritdoc />
    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        return dialog.ShowDialog(Owner) == true ? dialog.FolderName : null;
    }

    /// <inheritdoc />
    public string? PickSaveFile(string title, string filter, string defaultName)
    {
        var dialog = new SaveFileDialog { Title = title, Filter = filter, FileName = defaultName };
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    /// <inheritdoc />
    public string? PickOpenFile(string title, string filter, string? initialDirectory = null)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
            dialog.InitialDirectory = initialDirectory;
        return dialog.ShowDialog(Owner) == true ? dialog.FileName : null;
    }

    /// <inheritdoc />
    public bool? AskNegativesCollection(string folderName)
    {
        var window = new NegativesCollectionWindow(folderName) { Owner = Owner };
        return window.ShowDialog() == true ? window.IsNegatives : null;
    }

    /// <inheritdoc />
    public CoverCrop? CropCover(string imagePath, double aspect, CoverCrop? initial = null,
        string? title = null, string? description = null)
    {
        var window = new CoverCropWindow(imagePath, aspect, initial, title, description) { Owner = Owner };
        return window.ShowDialog() == true ? window.Crop : null;
    }

    /// <inheritdoc />
    public bool Confirm(string title, string message, string confirmText = "Aceptar", bool danger = false,
        string cancelText = "Cancelar")
    {
        var window = new ConfirmWindow(title, message, confirmText, cancelText, danger) { Owner = Owner };
        return window.ShowDialog() == true && window.Result;
    }

    /// <inheritdoc />
    public void ShowError(string title, string message)
    {
        // Los errores de tareas en segundo plano llegan desde otros hilos: el diálogo se abre en
        // el hilo de interfaz, que es el único que puede tocar la ventana principal.
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => ShowError(title, message));
            return;
        }

        Window? owner = Owner;
        if (owner is null)
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        else
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    /// <inheritdoc />
    public void ShowInfo(string title, string message)
    {
        Window? owner = Owner;
        if (owner is null)
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <inheritdoc />
    public string? Prompt(string title, string label, string? initial = null,
        IReadOnlyList<string>? suggestions = null)
    {
        var window = new PromptWindow(title, label, initial, suggestions) { Owner = Owner };
        return window.ShowDialog() == true ? window.Value : null;
    }

    /// <inheritdoc />
    public void Toast(string message, string? actionText = null, Action? action = null)
    {
        // Igual que ShowError: los avisos de tareas en segundo plano se crean en el hilo de
        // interfaz, porque una ventana WPF solo puede nacer en un hilo STA.
        if (Application.Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => Toast(message, actionText, action));
            return;
        }

        CloseToast();

        var border = new Border
        {
            Background = TryBrush("Argos.Brush.Card", Brushes.White),
            BorderBrush = TryBrush("Argos.Brush.StrokeSubtle", Brushes.LightGray),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 8, 16, 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 24,
                ShadowDepth = 8,
                Direction = 270,
                Opacity = 0.16,
                Color = Colors.Black,
            },
            Child = BuildToastContent(message, actionText, action),
        };

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowActivated = false,
            ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = border,
        };

        Window? owner = ToastOwner();
        // Con dueño, el aviso queda por encima de Argos sin taparle otras aplicaciones; sin él
        // (Argos minimizado o aún sin ventana), por encima de todo para que no se pierda.
        if (owner is not null)
            window.Owner = owner;
        else
            window.Topmost = true;

        _toast = window;
        window.Show();
        PositionToast(window, owner);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ToastSeconds) };
        _toastTimer.Tick += (_, _) => CloseToast();
        _toastTimer.Start();
    }

    private UIElement BuildToastContent(string message, string? actionText, Action? action)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock
        {
            Text = message,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = ToastMaxTextWidth,
            Margin = new Thickness(0, 0, action is not null ? 12 : 0, 0),
        });

        if (action is not null && actionText is not null)
        {
            var button = new Button
            {
                Content = actionText,
                MinWidth = 72,
                Padding = new Thickness(12, 4, 12, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            button.Click += (_, _) =>
            {
                // Primero se retira el aviso; después se ejecuta la acción (deshacer/rehacer).
                CloseToast();
                action();
            };
            panel.Children.Add(button);
        }

        return panel;
    }

    private void CloseToast()
    {
        _toastTimer?.Stop();
        _toastTimer = null;
        _toast?.Close();
        _toast = null;
    }

    /// <summary>Ventana de Argos que recibe el aviso: la activa (visor incluido) o la principal.</summary>
    private static Window? ToastOwner()
    {
        Application? app = Application.Current;
        if (app is null)
            return null;

        Window? active = app.Windows.OfType<Window>().FirstOrDefault(static w => w.IsActive && w.IsVisible);
        Window? candidate = active ?? app.MainWindow;
        return candidate is { IsVisible: true } && candidate.WindowState != WindowState.Minimized
            ? candidate
            : null;
    }

    /// <summary>
    /// Coloca el aviso abajo a la derecha dentro de la ventana de Argos; sin ventana, abajo a la
    /// derecha del área de trabajo. Con un monitor panorámico el aviso queda así a la vista.
    /// </summary>
    private static void PositionToast(Window window, Window? owner)
    {
        Rect area = owner is not null && TryScreenBounds(owner, out Rect bounds)
            ? bounds
            : SystemParameters.WorkArea;
        Point place = ToastPlacement(area, new Size(window.ActualWidth, window.ActualHeight), ToastMargin);
        window.Left = place.X;
        window.Top = place.Y;
    }

    /// <summary>
    /// Esquina superior izquierda del aviso dentro de <paramref name="area"/>, con margen abajo y a
    /// la derecha; si el aviso no cabe, se pega a la esquina superior izquierda del área.
    /// </summary>
    public static Point ToastPlacement(Rect area, Size toast, double margin) => new(
        Math.Max(area.Left, area.Right - toast.Width - margin),
        Math.Max(area.Top, area.Bottom - toast.Height - margin));

    /// <summary>
    /// Rectángulo en pantalla (unidades WPF) del contenido de la ventana. Se mide sobre el
    /// contenido porque Left/Top de una ventana maximizada dan la posición restaurada.
    /// </summary>
    private static bool TryScreenBounds(Window owner, out Rect bounds)
    {
        bounds = Rect.Empty;
        if (owner.Content is not FrameworkElement root || !root.IsLoaded ||
            PresentationSource.FromVisual(root)?.CompositionTarget is not { } target)
        {
            return false;
        }

        Matrix fromDevice = target.TransformFromDevice;
        Point topLeft = fromDevice.Transform(root.PointToScreen(new Point(0, 0)));
        Point bottomRight = fromDevice.Transform(root.PointToScreen(new Point(root.ActualWidth, root.ActualHeight)));
        bounds = new Rect(topLeft, bottomRight);
        return bounds.Width > 0 && bounds.Height > 0;
    }

    private static Brush TryBrush(string key, Brush fallback) =>
        Application.Current?.TryFindResource(key) as Brush ?? fallback;

    private static void ApplyStyle(Button button, string key)
    {
        if (Application.Current?.TryFindResource(key) is Style style)
            button.Style = style;
    }

    private static void ApplyTextStyle(TextBlock block, string key)
    {
        if (Application.Current?.TryFindResource(key) is Style style)
            block.Style = style;
    }

    private static Window? Owner => Application.Current?.MainWindow is { IsLoaded: true } window ? window : null;

    /// <summary>Diálogo de confirmación con el estilo de DISENO, con texto y color propios.</summary>
    private sealed class ConfirmWindow : Window
    {
        public ConfirmWindow(string title, string message, string confirmText, string cancelText, bool danger)
        {
            Title = title;
            Width = ConfirmWidth;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = TryBrush("Argos.Brush.Card", Brushes.White);

            var root = new DockPanel();

            var footer = new Border
            {
                Background = TryBrush("Argos.Brush.CardSecondary", Brushes.WhiteSmoke),
                BorderBrush = TryBrush("Argos.Brush.StrokeSubtle", Brushes.LightGray),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(24, 16, 24, 16),
            };

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
            };

            var confirm = new Button { Content = confirmText, MinWidth = ButtonMinWidth, Margin = new Thickness(0, 0, ButtonGap, 0), IsDefault = true };
            ApplyStyle(confirm, danger ? "Argos.Button.Danger" : "Argos.Button.Primary");
            confirm.Click += (_, _) => { Result = true; DialogResult = true; };

            var cancel = new Button { Content = cancelText, MinWidth = ButtonMinWidth, IsCancel = true };
            ApplyStyle(cancel, "Argos.Button.Secondary");

            // Orden de Windows: la acción principal a la izquierda de la secundaria.
            buttons.Children.Add(confirm);
            buttons.Children.Add(cancel);
            footer.Child = buttons;
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);

            var content = new StackPanel { Margin = new Thickness(DialogPadding) };
            var titleBlock = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap };
            ApplyTextStyle(titleBlock, "Argos.Text.Subtitle");
            content.Children.Add(titleBlock);

            var messageBlock = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
            };
            ApplyTextStyle(messageBlock, "Argos.Text.Body");
            content.Children.Add(messageBlock);
            root.Children.Add(content);

            Content = root;
            Loaded += (_, _) => confirm.Focus();
        }

        /// <summary>Resultado aceptado por el usuario.</summary>
        public bool Result { get; private set; }
    }

    /// <summary>Alta de colección: casilla para marcar que es de negativos.</summary>
    private sealed class NegativesCollectionWindow : Window
    {
        private readonly CheckBox _negatives;

        public NegativesCollectionWindow(string folderName)
        {
            Title = "Añadir colección";
            Width = ConfirmWidth;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;
            Background = TryBrush("Argos.Brush.Card", Brushes.White);

            var panel = new StackPanel { Margin = new Thickness(DialogPadding) };
            var title = new TextBlock { Text = $"Añadir «{folderName}»", TextWrapping = TextWrapping.Wrap };
            ApplyTextStyle(title, "Argos.Text.Subtitle");
            panel.Children.Add(title);

            var message = new TextBlock
            {
                Text = "Si es una colección de negativos, cada subcarpeta de primer nivel será un carrete " +
                       "y el nombre de la carpeta será su código en Almendros.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
            };
            ApplyTextStyle(message, "Argos.Text.Body");
            panel.Children.Add(message);

            _negatives = new CheckBox
            {
                Content = "Colección de negativos: cada subcarpeta es un carrete",
                Margin = new Thickness(0, 16, 0, 0),
            };
            panel.Children.Add(_negatives);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 24, 0, 0),
            };
            var ok = new Button
            {
                Content = "Añadir",
                MinWidth = ButtonMinWidth,
                Margin = new Thickness(0, 0, ButtonGap, 0),
                IsDefault = true,
            };
            ApplyStyle(ok, "Argos.Button.Primary");
            ok.Click += (_, _) => DialogResult = true;

            var cancel = new Button { Content = "Cancelar", MinWidth = ButtonMinWidth, IsCancel = true };
            ApplyStyle(cancel, "Argos.Button.Secondary");
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            Content = panel;
            Loaded += (_, _) => _negatives.Focus();
        }

        /// <summary>La colección se marcó como de negativos.</summary>
        public bool IsNegatives => _negatives.IsChecked == true;
    }

    /// <summary>Ventana mínima para pedir un nombre, con sugerencias opcionales.</summary>
    private sealed class PromptWindow : Window
    {
        private readonly ComboBox _input;

        public PromptWindow(string title, string label, string? initial, IReadOnlyList<string>? suggestions)
        {
            Title = title;
            Width = 400;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.NoResize;

            var panel = new StackPanel { Margin = new Thickness(20) };
            panel.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8) });

            _input = new ComboBox
            {
                IsEditable = true,
                Text = initial ?? string.Empty,
                MinHeight = 32,
                Padding = new Thickness(8, 4, 8, 4),
            };
            if (suggestions is { Count: > 0 })
                _input.ItemsSource = suggestions;
            panel.Children.Add(_input);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 16, 0, 0),
            };
            var ok = new Button { Content = "Aceptar", MinWidth = 88, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
            ok.Click += (_, _) => { DialogResult = true; };
            var cancel = new Button { Content = "Cancelar", MinWidth = 88, IsCancel = true };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            panel.Children.Add(buttons);

            Content = panel;
            Loaded += (_, _) => _input.Focus();
        }

        /// <summary>Texto aceptado.</summary>
        public string Value => _input.Text;
    }
}
