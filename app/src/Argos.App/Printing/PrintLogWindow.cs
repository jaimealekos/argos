using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.Shell;
using Argos.Core.Printing;
using Argos.Core.Storage;
using LogRow = Argos.Core.Printing.PrintLogRow;

namespace Argos.App.Printing;

/// <summary>
/// Registro de impresión: los trabajos de esta colección o la suma de todas, agrupados por día y
/// de más reciente a más antiguo. El diseño viene de photoking, con los colores y textos de Argos.
/// </summary>
public static class PrintLogWindow
{
    private const double MaxWidth = 1080;
    private const double MinWidth = 680;
    private const double WidthFraction = 0.92;
    private const double HeightFraction = 0.85;
    private const double ChromeHeight = 250;
    private const double MinScrollHeight = 160;
    private const double RowHeight = 56;

    /// <summary>Abre la ventana modal sobre la ventana principal.</summary>
    public static void Show(AppServices services, Window? owner)
    {
        if (services is null)
            throw new ArgumentNullException(nameof(services));

        Window window = PrintWindows.MakeWindow("Registro de impresión", owner);
        var view = new PrintLogView(services, window);
        window.Content = view.Root;
        window.ContentRendered += (_, _) => view.FocusList();
        window.ShowDialog();
    }

    private sealed class RowView
    {
        public required Border Box;
        public required LogRow Data;
        public required bool Odd;
        public readonly List<DependencyObject> Secondary = [];

        public bool CanOpen => Data.Entry.PhotoId is not null && Data.Entry.PhotoRelPath is not null;
    }

    private sealed class PrintLogView
    {
        private readonly AppServices _services;
        private readonly Window _window;
        private readonly StackPanel _list = new()
        {
            Margin = new Thickness(12, 8, 12, 12),
            Focusable = true,
            FocusVisualStyle = null,
        };
        private readonly ScrollViewer _scroll;
        private readonly Grid _titles;
        private readonly TextBlock _footer;
        private readonly TextBlock _unavailable;
        private TextBlock _subtitle = null!;
        private readonly StackPanel _selector = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        private readonly RadioButton _thisCollection;
        private readonly RadioButton _allCollections;
        private readonly Button _show;
        private readonly Button _close;
        private readonly List<RowView> _rows = [];
        private readonly double _width;
        private readonly bool _hasSession;
        private readonly DateTime _today = DateTime.Today;
        private bool _quality;
        private bool _all;
        private bool _closed;
        private int _loadVersion;
        private int _selected = -1;
        private int _hover = -1;

        public DockPanel Root { get; }

        public PrintLogView(AppServices services, Window window)
        {
            _services = services;
            _window = window;
            _hasSession = services.Session is not null;
            _all = !_hasSession;
            Rect area = SystemParameters.WorkArea;
            _width = Math.Clamp(Math.Floor(area.Width * WidthFraction), MinWidth, MaxWidth);
            _quality = _width >= 860;

            _titles = BuildTitles();
            _scroll = BuildScroll(area);
            _footer = PrintTheme.Label("", "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            _footer.VerticalAlignment = VerticalAlignment.Center;
            _footer.TextTrimming = TextTrimming.CharacterEllipsis;
            _footer.Margin = new Thickness(0, 0, 16, 0);

            _unavailable = PrintTheme.Label("", "Argos.Brush.Warning", "Argos.Text.Caption");
            _unavailable.VerticalAlignment = VerticalAlignment.Center;
            _unavailable.Margin = new Thickness(0, 6, 0, 0);

            _subtitle = PrintTheme.Label(SubtitleText(), "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            _subtitle.Margin = new Thickness(0, 4, 0, 0);

            _thisCollection = new RadioButton
            {
                Content = "Esta colección",
                GroupName = "printlog",
                IsChecked = true,
                IsEnabled = _hasSession,
                Margin = new Thickness(0, 0, 16, 0),
            };
            _allCollections = new RadioButton
            {
                Content = "Todas las colecciones",
                GroupName = "printlog",
                IsChecked = !_hasSession,
            };
            _thisCollection.Checked += (_, _) => { if (_all != false) Switch(false); };
            _allCollections.Checked += (_, _) => { if (_all != true) Switch(true); };
            _selector.Children.Add(_thisCollection);
            _selector.Children.Add(_allCollections);

            _show = new Button { Content = "Mostrar en carpeta", MinWidth = 140, Height = 32 };
            PrintTheme.Styled(_show, "Argos.Button.Secondary");
            _show.Click += (_, _) => ShowInFolder();
            _close = new Button { Content = "Cerrar", MinWidth = 96, Height = 32, Margin = new Thickness(8, 0, 0, 0) };
            PrintTheme.Styled(_close, "Argos.Button.Primary");
            _close.IsDefault = true;
            _close.Click += (_, _) => _window.DialogResult = false;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(_show);
            buttons.Children.Add(_close);

            Border header = BuildHeader();
            Border titles = new()
            {
                BorderBrush = PrintTheme.Brush("Argos.Brush.StrokeSubtle", Brushes.LightGray),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = _titles,
            };
            var barInner = new DockPanel { Margin = new Thickness(24, 12, 24, 12), LastChildFill = true };
            DockPanel.SetDock(buttons, Dock.Right);
            barInner.Children.Add(buttons);
            barInner.Children.Add(_footer);
            Border bar = new()
            {
                BorderBrush = PrintTheme.Brush("Argos.Brush.StrokeSubtle", Brushes.LightGray),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = barInner,
            };

            Root = new DockPanel
            {
                Background = PrintTheme.Brush("Argos.Brush.Window", Brushes.White),
                LastChildFill = true,
                UseLayoutRounding = true,
                Width = _width,
            };
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(titles, Dock.Top);
            DockPanel.SetDock(bar, Dock.Bottom);
            Root.Children.Add(header);
            Root.Children.Add(titles);
            Root.Children.Add(bar);
            Root.Children.Add(_scroll);

            _scroll.Content = _list;
            WireKeys();
            _window.Closed += (_, _) => _closed = true;
            _list.Loaded += (_, _) => _list.Focus();
            _close.Loaded += (_, _) => { if (_rows.Count == 0) _close.Focus(); };
            LoadRows();
        }

        public void FocusList()
        {
            if (_rows.Count > 0)
                _list.Focus();
        }

        private Border BuildHeader()
        {
            var stack = new StackPanel { Margin = new Thickness(24, 20, 24, 16) };
            TextBlock title = PrintTheme.Label("Registro de impresión", styleKey: "Argos.Text.Subtitle");
            stack.Children.Add(title);
            stack.Children.Add(_subtitle);
            stack.Children.Add(_selector);
            stack.Children.Add(_unavailable);
            return new Border
            {
                BorderBrush = PrintTheme.Brush("Argos.Brush.StrokeSubtle", Brushes.LightGray),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = stack,
            };
        }

        private Grid BuildTitles()
        {
            var grid = ColumnGrid();
            grid.Margin = new Thickness(24, 8, 24, 8);
            AddTitle(grid, "Hora", 0, HorizontalAlignment.Left);
            AddTitle(grid, "Papel", 2, HorizontalAlignment.Left);
            AddTitle(grid, "Fichero", 4, HorizontalAlignment.Left);
            if (_quality)
                AddTitle(grid, "Calidad", 6, HorizontalAlignment.Left);
            AddTitle(grid, "Resolución", 8, HorizontalAlignment.Right);
            if (_all)
                AddTitle(grid, "Colección", 10, HorizontalAlignment.Left);
            return grid;
        }

        private static void AddTitle(Grid grid, string text, int column, HorizontalAlignment alignment)
        {
            TextBlock title = PrintTheme.Label(text, "Argos.Brush.TextSecondary", "Argos.Text.CaptionStrong");
            title.HorizontalAlignment = alignment;
            Grid.SetColumn(title, column);
            grid.Children.Add(title);
        }

        private ScrollViewer BuildScroll(Rect area)
        {
            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Focusable = false,
                MinHeight = MinScrollHeight,
                MaxHeight = Math.Max(MinScrollHeight, Math.Floor(area.Height * HeightFraction) - ChromeHeight),
            };
            scroll.ScrollChanged += (_, _) =>
            {
                double gutter = scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible
                    ? SystemParameters.VerticalScrollBarWidth
                    : 0;
                _titles.Margin = new Thickness(24, 8, 24 + gutter, 8);
            };
            return scroll;
        }

        private void Switch(bool all)
        {
            _all = all;
            _subtitle.Text = SubtitleText();
            LoadRows();
        }

        private string SubtitleText() => _all ? "Todas las colecciones" : "Esta colección";

        private async void LoadRows()
        {
            int version = ++_loadVersion;
            _data = [];
            _unavailable.Text = "";
            _unavailable.ToolTip = null;
            _rows.Clear();
            _selected = -1;
            _hover = -1;
            _list.Children.Clear();
            _list.Children.Add(BuildNotice("Cargando…", "Leyendo el registro de impresión."));
            _footer.Text = "Cargando…";
            _show.IsEnabled = false;
            RebuildTitles();

            LoadResult result;
            try
            {
                bool all = _all;
                result = await Task.Run(() => Read(all)).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (_closed || version != _loadVersion)
                    return;

                _list.Children.Clear();
                _list.Children.Add(BuildNotice("No se pudo leer el registro", ex.Message));
                _footer.Text = "No se pudo leer el registro";
                return;
            }

            if (_closed || version != _loadVersion)
                return;

            _data = result.Rows;
            _unavailable.Text = result.Unavailable;
            _unavailable.ToolTip = result.UnavailableTip;
            FillRows();
        }

        private void RebuildTitles()
        {
            _titles.Children.Clear();
            _titles.ColumnDefinitions.Clear();
            foreach (ColumnDefinition column in ColumnGrid().ColumnDefinitions)
                _titles.ColumnDefinitions.Add(new ColumnDefinition { Width = column.Width });
            AddTitle(_titles, "Hora", 0, HorizontalAlignment.Left);
            AddTitle(_titles, "Papel", 2, HorizontalAlignment.Left);
            AddTitle(_titles, "Fichero", 4, HorizontalAlignment.Left);
            if (_quality)
                AddTitle(_titles, "Calidad", 6, HorizontalAlignment.Left);
            AddTitle(_titles, "Resolución", 8, HorizontalAlignment.Right);
            if (_all)
                AddTitle(_titles, "Colección", 10, HorizontalAlignment.Left);
        }

        private void FillRows()
        {
            _list.Children.Clear();
            _rows.Clear();
            _selected = -1;
            _hover = -1;
            if (_data.Count == 0)
            {
                _list.Children.Add(BuildEmpty());
                _footer.Text = "Sin impresiones";
                UpdateShowButton();
                return;
            }

            int start = 0;
            while (start < _data.Count)
            {
                DateTime day = _data[start].Entry.When.Date;
                int end = start;
                while (end < _data.Count && _data[end].Entry.When.Date == day) end++;
                _list.Children.Add(BuildDayHeader(_data[start..end], first: start == 0));
                for (int i = start; i < end; i++)
                    AddRow(_data[i], odd: (i - start) % 2 == 0);
                start = end;
            }

            int copies = _data.Sum(row => row.Entry.Copies);
            _footer.Text =
                $"{Plural(_data.Count, "impresión", "impresiones")} · {Plural(copies, "copia", "copias")}";
            Select(0);
        }

        private sealed record LoadResult(List<LogRow> Rows, string Unavailable, string? UnavailableTip);

        private LoadResult Read(bool all)
        {
            if (all)
            {
                List<(string Root, string Name)> collections = _services.Settings.Collections
                    .Select(collection => (collection.Path, collection.Name))
                    .ToList();
                PrintLogAllResult result = PrintLogRepository.ListAll(collections);
                int unavailable = result.UnavailableCollections.Count;
                return new LoadResult(
                    result.Rows.ToList(),
                    unavailable == 0
                        ? ""
                        : Plural(unavailable, "colección no disponible", "colecciones no disponibles"),
                    unavailable == 0
                        ? null
                        : string.Join(Environment.NewLine, result.UnavailableCollections));
            }

            if (_services.Session is not { } session)
                return new LoadResult([], "", null);

            string name = _services.SettingsStore.ResolveName(_services.Settings, session.RootPath);
            string root = session.RootPath;
            var rows = PrintLogRepository.List(session)
                .Select(entry => new LogRow(name, root, entry))
                .ToList();
            foreach ((string pendingRoot, PrintLogEntry entry) in PrintLogRepository.ListPending())
            {
                if (SameRoot(pendingRoot, root))
                    rows.Add(new LogRow(name, pendingRoot, entry));
            }

            rows.Sort((left, right) => right.Entry.When.CompareTo(left.Entry.When));
            return new LoadResult(rows, "", null);
        }

        private static bool SameRoot(string left, string right)
            => Path.GetFullPath(left)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Equals(
                    Path.GetFullPath(right)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);

        private static string Plural(int count, string singular, string plural)
            => count == 1 ? $"1 {singular}" : $"{count} {plural}";

        private static FrameworkElement BuildNotice(string title, string detail)
        {
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(24),
            };
            TextBlock first = PrintTheme.Label(title, styleKey: "Argos.Text.Subtitle");
            first.HorizontalAlignment = HorizontalAlignment.Center;
            TextBlock second = PrintTheme.Label(detail, "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            second.HorizontalAlignment = HorizontalAlignment.Center;
            second.Margin = new Thickness(0, 4, 0, 0);
            second.TextWrapping = TextWrapping.Wrap;
            stack.Children.Add(first);
            stack.Children.Add(second);
            return new Grid { MinHeight = MinScrollHeight, Children = { stack } };
        }

        private List<LogRow> _data = [];

        private FrameworkElement BuildEmpty()
        {
            var stack = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            TextBlock first = PrintTheme.Label("Todavía no se ha impreso nada",
                styleKey: "Argos.Text.Subtitle");
            first.HorizontalAlignment = HorizontalAlignment.Center;
            TextBlock second = PrintTheme.Label(
                "Los trabajos de Preparar e imprimir (Ctrl+P) aparecen aquí.",
                "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            second.HorizontalAlignment = HorizontalAlignment.Center;
            second.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(first);
            stack.Children.Add(second);
            return new Grid { MinHeight = MinScrollHeight, Children = { stack } };
        }

        private FrameworkElement BuildDayHeader(IReadOnlyList<LogRow> day, bool first)
        {
            DateTime date = day[0].Entry.When.Date;
            string title = date == _today ? "Hoy"
                : date == _today.AddDays(-1) ? "Ayer"
                : date.ToString("ddd d MMM yyyy", new CultureInfo("es-ES"));
            int copies = day.Sum(row => row.Entry.Copies);

            var grid = new Grid { Margin = new Thickness(12, first ? 8 : 16, 12, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(PrintTheme.Label(title, styleKey: "Argos.Text.BodyStrong"));
            TextBlock total = PrintTheme.Label(Plural(copies, "copia", "copias"),
                "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            total.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(total, 1);
            grid.Children.Add(total);

            var stack = new StackPanel();
            stack.Children.Add(grid);
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = PrintTheme.Brush("Argos.Brush.StrokeSubtle", Brushes.LightGray),
                Margin = new Thickness(12, 6, 12, 4),
                SnapsToDevicePixels = true,
            });
            AutomationProperties.SetName(stack, $"{title}, {Plural(copies, "copia", "copias")}");
            return stack;
        }

        private void AddRow(LogRow data, bool odd)
        {
            var grid = ColumnGrid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(18) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });

            var row = new RowView
            {
                Box = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(11, 7, 11, 7),
                    BorderThickness = new Thickness(1),
                    BorderBrush = Brushes.Transparent,
                    SnapsToDevicePixels = true,
                    Child = grid,
                },
                Data = data,
                Odd = odd,
            };

            Brush main = PrintTheme.Brush("Argos.Brush.TextPrimary", Brushes.Black);
            TextBlock time = RowCell(data.Entry.When.ToString("HH:mm", CultureInfo.InvariantCulture), main, row);
            time.ToolTip = data.Entry.When.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Place(grid, time, 0, 0);
            Place(grid, RowCell(data.Entry.SheetName, main, row), 0, 2);
            Place(grid, BuildFileCell(data, row, main), 0, 4);
            if (_quality)
            {
                Place(grid, data.Entry.Quality is null
                    ? RowCell("—", PrintTheme.Brush("Argos.Brush.TextTertiary", Brushes.Gray), row)
                    : RowCell(data.Entry.Quality, main, row), 0, 6);
            }

            TextBlock dpi = RowCell($"{data.Entry.Dpi} dpi", main, row);
            dpi.HorizontalAlignment = HorizontalAlignment.Right;
            Place(grid, dpi, 0, 8);
            if (_all)
                Place(grid, RowCell(data.CollectionName, PrintTheme.Brush("Argos.Brush.TextSecondary", Brushes.DimGray), row), 0, 10);

            TextBlock details = BuildDetails(data.Entry, row);
            Place(grid, details, 2, 2);
            Grid.SetColumnSpan(details, _all ? 7 : 5);
            TextBlock pixels = PrintTheme.Label($"{data.Entry.PixelWidth} × {data.Entry.PixelHeight} px",
                "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            pixels.HorizontalAlignment = HorizontalAlignment.Right;
            row.Secondary.Add(pixels);
            Place(grid, pixels, 2, 8);

            AutomationProperties.SetName(row.Box,
                $"{data.Entry.When.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}, " +
                $"{data.Entry.SheetName}, {data.Entry.PhotoRelPath ?? "foto"}, {data.Entry.Dpi} dpi");
            _rows.Add(row);
            _list.Children.Add(row.Box);
            WireRow(_rows.Count - 1);
        }

        private static TextBlock RowCell(string text, Brush brush, RowView row)
        {
            TextBlock cell = PrintTheme.Label(text);
            cell.Foreground = brush;
            cell.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Secondary.Add(cell);
            return cell;
        }

        private static void Place(Grid grid, UIElement child, int rowIndex, int column)
        {
            Grid.SetRow(child, rowIndex);
            Grid.SetColumn(child, column);
            grid.Children.Add(child);
        }

        private FrameworkElement BuildFileCell(LogRow row, RowView visual, Brush main)
        {
            var cell = new Grid { ClipToBounds = true };
            string? path = row.Entry.PhotoRelPath;
            if (path is null)
            {
                cell.Children.Add(RowCell("Foto desconocida", PrintTheme.Brush("Argos.Brush.TextTertiary", Brushes.Gray), visual));
                return cell;
            }

            var line = new StackPanel { Orientation = Orientation.Horizontal };
            TextBlock name = PrintTheme.Label(Path.GetFileName(path), styleKey: "Argos.Text.BodyStrong");
            name.Foreground = main;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            line.Children.Add(name);

            string folder = Path.GetDirectoryName(path) ?? "";
            TextBlock folderText = RowCell(folder, PrintTheme.Brush("Argos.Brush.TextSecondary", Brushes.DimGray), visual);
            folderText.Margin = new Thickness(8, 0, 0, 0);
            folderText.ToolTip = path;
            line.Children.Add(folderText);
            cell.Children.Add(line);
            return cell;
        }

        private TextBlock BuildDetails(PrintLogEntry entry, RowView row)
        {
            var parts = new List<(string Text, Brush? Brush)>();
            if (entry.Enlargement > 1.005)
                parts.Add(($"Ampliado {entry.Enlargement.ToString("0.00", CultureInfo.InvariantCulture)}×",
                    PrintTheme.Brush("Argos.Brush.Warning", Brushes.DarkGoldenrod)));
            if (entry.Copies > 1)
                parts.Add(($"{entry.Copies} copias", null));
            if (!_quality && entry.Quality is not null)
                parts.Add((entry.Quality, null));
            if (entry.PaperType is not null)
                parts.Add((entry.PaperType, null));
            if (entry.PaperSize is not null)
                parts.Add((entry.PaperSize, null));
            if (entry.Borderless)
                parts.Add(("Sin márgenes", null));
            parts.Add((entry.Profile ?? "Color del controlador", null));
            parts.Add((entry.Printer, null));

            TextBlock details = PrintTheme.Label("", "Argos.Brush.TextSecondary", "Argos.Text.Caption");
            details.TextTrimming = TextTrimming.CharacterEllipsis;
            for (int i = 0; i < parts.Count; i++)
            {
                if (i > 0)
                    details.Inlines.Add(new Run(" · "));
                var run = new Run(parts[i].Text);
                if (parts[i].Brush is Brush brush)
                    run.Foreground = brush;
                details.Inlines.Add(run);
            }

            details.ToolTip = string.Join(" · ", parts.Select(part => part.Text));
            row.Secondary.Add(details);
            return details;
        }

        private void WireRow(int index)
        {
            RowView row = _rows[index];
            row.Box.MouseEnter += (_, _) => { _hover = index; Paint(index); };
            row.Box.MouseLeave += (_, _) => { if (_hover == index) _hover = -1; Paint(index); };
            row.Box.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                Select(index);
                _list.Focus();
                if (e.ClickCount == 2)
                    OpenSelected();
            };
            Paint(index);
        }

        private void Paint(int index)
        {
            RowView row = _rows[index];
            bool selected = index == _selected;
            row.Box.Background = selected
                ? PrintTheme.Brush("Argos.Brush.SelectionFill", Brushes.LightYellow)
                : index == _hover
                    ? PrintTheme.Brush("Argos.Brush.FillSubtleHover", Brushes.WhiteSmoke)
                    : row.Odd
                        ? Brushes.Transparent
                        : PrintTheme.Brush("Argos.Brush.CardSecondary", Brushes.WhiteSmoke);
            row.Box.BorderBrush = selected && _list.IsKeyboardFocused
                ? PrintTheme.Brush("Argos.Brush.Accent", Brushes.SteelBlue)
                : Brushes.Transparent;
        }

        private void Select(int index)
        {
            if (_rows.Count == 0)
                return;
            index = Math.Clamp(index, 0, _rows.Count - 1);
            int previous = _selected;
            _selected = index;
            if (previous >= 0 && previous != index)
                Paint(previous);
            Paint(index);
            _rows[index].Box.BringIntoView();
            UpdateShowButton();
        }

        private void UpdateShowButton() => _show.IsEnabled = _selected >= 0 && _rows[_selected].CanOpen;

        private void OpenSelected()
        {
            if (_selected < 0 || !_rows[_selected].CanOpen)
                return;

            RowView row = _rows[_selected];
            if (_services.Session is { } session &&
                string.Equals(Path.GetFullPath(session.RootPath), Path.GetFullPath(row.Data.CollectionRoot),
                    StringComparison.OrdinalIgnoreCase))
            {
                long photoId = row.Data.Entry.PhotoId!.Value;
                _window.DialogResult = true;
                Argos.App.Viewer.ViewerModule.Open(_services, new[] { photoId });
                return;
            }

            ShowInFolder();
        }

        private void ShowInFolder()
        {
            if (_selected < 0 || !_rows[_selected].CanOpen)
                return;

            RowView row = _rows[_selected];
            string path = Path.Combine(row.Data.CollectionRoot, row.Data.Entry.PhotoRelPath!);
            try
            {
                Process.Start("explorer.exe", $"/select,\"{path}\"");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _footer.Text = $"No se pudo abrir la carpeta: {ex.Message}";
                _footer.Foreground = PrintTheme.Brush("Argos.Brush.Warning", Brushes.DarkGoldenrod);
            }
        }

        private void WireKeys()
        {
            _list.GotKeyboardFocus += (_, _) => { if (_selected >= 0) Paint(_selected); };
            _list.LostKeyboardFocus += (_, _) => { if (_selected >= 0) Paint(_selected); };
            _list.PreviewKeyDown += (_, e) => OnListKey(e);

            _window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.P || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift)) !=
                    (ModifierKeys.Control | ModifierKeys.Shift))
                    return;
                e.Handled = true;
                if (!e.IsRepeat)
                    _window.DialogResult = false;
            };
        }

        private void OnListKey(KeyEventArgs e)
        {
            if (_rows.Count == 0)
                return;

            int page = (int)Math.Max(1, Math.Floor(_scroll.ViewportHeight / RowHeight));
            switch (e.Key)
            {
                case Key.Up: Select(_selected - 1); break;
                case Key.Down: Select(_selected + 1); break;
                case Key.PageUp: Select(_selected - page); break;
                case Key.PageDown: Select(_selected + page); break;
                case Key.Home: Select(0); break;
                case Key.End: Select(_rows.Count - 1); break;
                case Key.Enter: OpenSelected(); break;
                default: return;
            }

            e.Handled = true;
        }

        private Grid ColumnGrid()
        {
            var grid = new Grid();
            double[] widths = _all
                ? [56, 16, 152, 16, -1, _quality ? 16 : 0, _quality ? 104 : 0, 16, 112, 16, 160]
                : [56, 16, 152, 16, -1, _quality ? 16 : 0, _quality ? 104 : 0, 16, 112];
            foreach (double width in widths)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = width < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(width),
                });
            }

            return grid;
        }
    }
}
