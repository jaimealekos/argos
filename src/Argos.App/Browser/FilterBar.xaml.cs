using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Argos.App.Common;

namespace Argos.App.Browser;

/// <summary>
/// Fila de filtros a un clic (docs/diseno-grafico/tarea-39-filtros.md §4, §5): estrellas, escoger,
/// color, marcas y las dos acciones (filtros guardados y quitar todos). Su <c>DataContext</c> es el
/// <see cref="FilterBarViewModel"/> de la pantalla; Carpetas y Línea temporal usan una instancia
/// cada una. Sustituye al embudo y su menú.
/// </summary>
public partial class FilterBar : UserControl
{
    // Anchos de referencia de los grupos (§5.1), sin el hueco de separación.
    private const double StarsWidth = 122;
    private const double PickWidth = 86;
    private const double ColorWidth = 218;
    private const double MarksWidthOrganize = 58;
    private const double MarksWidthViewer = 30;
    private const double ActionsWidth = 68;
    private const double GroupGap = 8;
    private const double ActionsGap = 16;

    private FilterBarViewModel? _viewModel;

    /// <summary>Crea la fila de filtros.</summary>
    public FilterBar()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>Valor de estrellas que se pinta ahora mismo (el real o la previsualización del puntero).</summary>
    public static readonly DependencyProperty EffectiveRatingProperty =
        DependencyProperty.Register(nameof(EffectiveRating), typeof(int?), typeof(FilterBar),
            new PropertyMetadata(null));

    /// <summary>Valor de estrellas que se pinta ahora mismo.</summary>
    public int? EffectiveRating
    {
        get => (int?)GetValue(EffectiveRatingProperty);
        set => SetValue(EffectiveRatingProperty, value);
    }

    /// <summary>El puntero está sobre una estrella: se previsualizan 1…k en AccentText (§4.3).</summary>
    public static readonly DependencyProperty IsPreviewingProperty =
        DependencyProperty.Register(nameof(IsPreviewing), typeof(bool), typeof(FilterBar),
            new PropertyMetadata(false));

    /// <summary>El puntero está sobre una estrella.</summary>
    public bool IsPreviewing
    {
        get => (bool)GetValue(IsPreviewingProperty);
        set => SetValue(IsPreviewingProperty, value);
    }

    /// <summary>Ancho mínimo para la composición de una línea (§5.1), con el ancho real de los grupos.</summary>
    public double OneLineWidth(bool showFaces) =>
        StarsWidth + PickWidth + ColorWidth + (showFaces ? MarksWidthOrganize : MarksWidthViewer)
        + 3 * GroupGap + ActionsGap + ActionsWidth;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
            _viewModel.PropertyChanged -= OnViewModelChanged;

        _viewModel = DataContext as FilterBarViewModel;
        if (_viewModel is not null)
            _viewModel.PropertyChanged += OnViewModelChanged;

        if (!IsPreviewing)
            EffectiveRating = _viewModel?.MinRating;
        ApplyComposition(ActualWidth);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FilterBarViewModel.MinRating) && !IsPreviewing)
            EffectiveRating = _viewModel?.MinRating;
        else if (e.PropertyName == nameof(FilterBarViewModel.ShowUnnamedFacesFilter))
            ApplyComposition(ActualWidth);
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            ApplyComposition(e.NewSize.Width);
    }

    /// <summary>
    /// Coloca Color + Marcas en la misma línea que Estrellas y Escoger cuando caben (§5.1); por
    /// debajo, en una segunda línea. Nunca se oculta ni se recorta nada.
    /// </summary>
    private void ApplyComposition(double width)
    {
        bool showFaces = _viewModel?.ShowUnnamedFacesFilter ?? true;
        bool oneLine = width >= OneLineWidth(showFaces);

        if (oneLine)
        {
            MoveToLine(GroupsLine1, ColorGroup);
            MoveToLine(GroupsLine1, MarksGroup);
            ColorGroup.Margin = new Thickness(GroupGap, 0, 0, 0);
            MarksGroup.Margin = new Thickness(GroupGap, 0, 0, 0);
            SecondRow.Height = new GridLength(0);
            GroupsLine2.Visibility = Visibility.Collapsed;
        }
        else
        {
            MoveToLine(GroupsLine2, ColorGroup);
            MoveToLine(GroupsLine2, MarksGroup);
            ColorGroup.Margin = new Thickness(0);
            MarksGroup.Margin = new Thickness(GroupGap, 0, 0, 0);
            SecondRow.Height = new GridLength(40);
            GroupsLine2.Visibility = Visibility.Visible;
        }
    }

    /// <summary>Mueve un grupo entre las dos líneas sin duplicarlo.</summary>
    private static void MoveToLine(Panel target, UIElement child)
    {
        if (target.Children.Contains(child))
            return;

        if (child is FrameworkElement { Parent: Panel source })
            source.Children.Remove(child);
        target.Children.Add(child);
    }

    private void OnStarEnter(object sender, MouseEventArgs e)
    {
        if (sender is ToggleButton { Tag: string tag } && int.TryParse(tag, out int index))
        {
            IsPreviewing = true;
            EffectiveRating = index;
        }
    }

    private void OnStarsLeave(object sender, MouseEventArgs e)
    {
        IsPreviewing = false;
        EffectiveRating = _viewModel?.MinRating;
    }

    private void OnStarClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not ToggleButton { Tag: string tag } || !int.TryParse(tag, out int index))
            return;

        // Clic en la k actual = cualquiera; en otra k = «al menos k» (§4.3).
        _viewModel.MinRating = _viewModel.MinRating == index ? null : index;
        IsPreviewing = false;
        EffectiveRating = _viewModel.MinRating;
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => _viewModel?.ClearAll();

    private void OnSavedClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null)
            return;

        _viewModel.ReloadSavedFilters();
        var menu = new ContextMenu();
        IReadOnlyList<(long Id, string Name)> saved = _viewModel.SavedFilters;

        if (saved.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = "Aún no hay filtros guardados", IsEnabled = false });
        }
        else
        {
            foreach ((long id, string name) in saved)
            {
                var entry = new MenuItem { Header = BuildSavedHeader(name, id), IsChecked = _viewModel.MatchingSavedFilterId == id };
                long captured = id;
                entry.Click += (_, _) => _viewModel.ApplySavedFilter(captured);
                menu.Items.Add(entry);
            }
        }

        menu.Items.Add(new Separator());
        var save = new MenuItem
        {
            Header = "Guardar los filtros actuales…",
            IsEnabled = !_viewModel.Filter.IsEmpty,
        };
        save.Click += (_, _) => _viewModel.SaveFilterCommand.Execute(null);
        menu.Items.Add(save);

        ButtonMenu.Open(menu, SavedButton);
    }

    /// <summary>Fila del menú de guardados: nombre a la izquierda y papelera 28×28 a la derecha.</summary>
    private DockPanel BuildSavedHeader(string name, long id)
    {
        var header = new DockPanel { LastChildFill = true };
        var remove = new Button
        {
            Style = (Style)FindResource("Argos.Button.IconCompact"),
            Content = (string)FindResource("Argos.Glyph.Delete"),
            Width = 28,
            Height = 28,
            ToolTip = $"Borrar «{name}»",
        };
        System.Windows.Automation.AutomationProperties.SetName(remove, $"Borrar «{name}»");
        remove.Click += (_, args) =>
        {
            _viewModel?.DeleteSavedFilter(id);
            args.Handled = true;
        };
        DockPanel.SetDock(remove, Dock.Right);
        header.Children.Add(remove);
        header.Children.Add(new TextBlock
        {
            Text = name,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return header;
    }
}
