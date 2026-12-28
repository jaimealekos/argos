using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Argos.App.Printing;

/// <summary>Piezas comunes de las ventanas de impresión construidas en código.</summary>
internal static class PrintWindows
{
    private const double MinDpiScale = 0.25;
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>
    /// El monitor de la ventana propietaria en unidades independientes del dispositivo, con sus
    /// límites completos. El rectángulo de Windows viene en píxeles reales y la ventana se coloca
    /// en DIU, así que se divide por la escala; si el identificador no vale para saber la escala,
    /// se usan las métricas de WPF, que ya vienen en DIU.
    /// </summary>
    public static Rect MonitorInDiu(Window? owner)
    {
        IntPtr handle = owner is null ? IntPtr.Zero : new WindowInteropHelper(owner).Handle;
        double scale = handle == IntPtr.Zero ? 0 : GetDpiForWindow(handle) / 96.0;
        if (scale < MinDpiScale)
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);

        IntPtr monitor = MonitorFromWindow(handle, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);

        MonitorRect full = info.Monitor;
        return new Rect(full.Left / scale, full.Top / scale, full.Width / scale, full.Height / scale);
    }

    /// <summary>Ventana con el aspecto de Argos, centrada sobre la ventana que la abre.</summary>
    public static Window MakeWindow(string title, Window? owner, bool resizable = false)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = resizable ? SizeToContent.Manual : SizeToContent.WidthAndHeight,
            ResizeMode = resizable ? ResizeMode.CanResize : ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStyle = WindowStyle.SingleBorderWindow,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (owner is not null)
            window.Owner = owner;

        PrintTheme.Apply(window);
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !e.IsRepeat)
                window.DialogResult = false;
        };
        return window;
    }

    /// <summary>Barra inferior con Aceptar y Cancelar; <paramref name="left"/> es un extra opcional.</summary>
    public static DockPanel WithButtons(UIElement body, out Button ok, out Button cancel, Button? left = null)
    {
        ok = new Button { Content = "Aceptar", IsDefault = true, MinWidth = 92, Height = 32 };
        PrintTheme.Styled(ok, "Argos.Button.Primary");
        cancel = new Button { Content = "Cancelar", IsCancel = true, MinWidth = 92, Height = 32 };
        PrintTheme.Styled(cancel, "Argos.Button.Secondary");
        cancel.Margin = new Thickness(8, 0, 0, 0);

        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(cancel);
        right.Children.Add(ok);

        var bar = new DockPanel { LastChildFill = false, Margin = new Thickness(18, 0, 18, 16) };
        if (left is not null)
        {
            PrintTheme.Styled(left, "Argos.Button.Secondary");
            DockPanel.SetDock(left, Dock.Left);
            bar.Children.Add(left);
        }

        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);

        var root = new DockPanel
        {
            Background = PrintTheme.Brush("Argos.Brush.Window", Brushes.White),
            LastChildFill = true,
        };
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);
        root.Children.Add(body);
        return root;
    }

    /// <summary>Etiqueta de un campo o dato.</summary>
    public static TextBlock Label(string text, string brushKey = "Argos.Brush.TextPrimary",
        string styleKey = "Argos.Text.Body")
        => PrintTheme.Label(text, brushKey, styleKey);

    /// <summary>Campo de texto con el estilo de Argos.</summary>
    public static TextBox Field(string text)
    {
        var box = new TextBox { Text = text, MinWidth = 110, Margin = new Thickness(0, 4, 0, 4) };
        if (PrintTheme.Style("Argos.TextField") is { } style)
            box.Style = style;
        return box;
    }

    /// <summary>Fila de formulario con etiqueta y control.</summary>
    public static void AddRow(Grid grid, int row, string caption, UIElement field, string? suffix)
    {
        TextBlock label = Label(caption, "Argos.Brush.TextSecondary", "Argos.Text.Caption");
        Grid.SetRow(label, row);
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        UIElement content = field;
        if (suffix is not null)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal };
            panel.Children.Add(field);
            panel.Children.Add(Label(" " + suffix, "Argos.Brush.TextSecondary", "Argos.Text.Caption"));
            content = panel;
        }

        Grid.SetRow(content, row);
        Grid.SetColumn(content, 1);
        grid.Children.Add(content);
    }

    /// <summary>Cabecera numerada de un paso del asistente.</summary>
    public static TextBlock StepHeader(int number, string title, double top)
    {
        var block = new TextBlock { Margin = new Thickness(0, top, 0, 9) };
        if (PrintTheme.Style("Argos.Text.BodyStrong") is { } style)
            block.Style = style;
        block.Inlines.Add(new Run($"{number}    ")
        {
            Foreground = PrintTheme.Brush("Argos.Brush.Accent", Brushes.SteelBlue),
            FontWeight = FontWeights.Bold,
        });
        block.Inlines.Add(new Run(title) { FontWeight = FontWeights.SemiBold });
        return block;
    }

    /// <summary>Un tramo en negrita para los números que llevan el sentido.</summary>
    public static Run Strong(string text) => new(text) { FontWeight = FontWeights.Bold };

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public MonitorRect Monitor;
        public MonitorRect Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);
}
