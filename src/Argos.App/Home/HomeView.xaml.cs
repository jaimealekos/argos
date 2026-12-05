using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Argos.App.Common;
using Argos.Core.Collections;

namespace Argos.App.Home;

/// <summary>Pantalla de Inicio: cabecera, tarjetas de colección y tarjeta «Añadir colección».</summary>
public partial class HomeView : UserControl
{
    private HomeViewModel? _viewModel;
    private Point? _dragStart;
    private CollectionCard? _dragCard;
    private Button? _dropTarget;
    private bool _dropAfter;
    private bool _dragging;
    private bool _rebuildPending;
    private bool _hiddenOnce;
    private string? _focusCardPath;

    /// <summary>Crea la vista de Inicio.</summary>
    public HomeView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        IsVisibleChanged += OnIsVisibleChanged;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>La vista pide abrir los ajustes.</summary>
    public event EventHandler? SettingsRequested;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.Cards.CollectionChanged -= OnCardsChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as HomeViewModel;

        if (_viewModel is not null)
        {
            _viewModel.Cards.CollectionChanged += OnCardsChanged;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        Rebuild();
    }

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(HomeViewModel.IsOrdering))
            return;

        ClearDragState();
        Rebuild();
    }

    /// <summary>Al volver a Inicio se arranca sin el modo ordenar, aunque se activara antes de salir.</summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
        {
            _hiddenOnce = true;
            return;
        }

        if (_hiddenOnce && _viewModel?.IsOrdering == true)
            _viewModel.IsOrdering = false;
    }

    private void Rebuild()
    {
        // Un arrastre en curso conserva los botones: rehacerlos perdería el destino del soltado.
        if (_dragging)
        {
            _rebuildPending = true;
            return;
        }

        ClearDragState();
        CardsPanel.Children.Clear();
        if (_viewModel is null)
            return;

        var contentTemplate = (DataTemplate)FindResource("Argos.Home.CardContent");
        var cardStyle = (Style)FindResource("Argos.Home.CardButton");
        bool ordering = _viewModel.IsOrdering;

        foreach (CollectionCard card in _viewModel.Cards)
        {
            var button = new Button
            {
                Content = card,
                ContentTemplate = contentTemplate,
                Style = cardStyle,
            };

            if (ordering)
            {
                button.AllowDrop = true;
                button.PreviewMouseLeftButtonDown += OnCardMouseLeftButtonDown;
                button.PreviewMouseMove += OnCardMouseMove;
                button.DragEnter += OnCardDragOver;
                button.DragOver += OnCardDragOver;
                button.DragLeave += OnCardDragLeave;
                button.Drop += OnCardDrop;
            }
            else
            {
                button.Command = _viewModel.OpenCommand;
                button.CommandParameter = card;
            }

            CardsPanel.Children.Add(button);
        }

        var add = new Button
        {
            Style = (Style)FindResource("Argos.Home.AddButton"),
            Content = BuildAddContent(),
            Command = _viewModel.AddCommand,
        };
        CardsPanel.Children.Add(add);
        FocusPendingCard();
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel?.IsOrdering != true || sender is not Button button ||
            button.Content is not CollectionCard card)
            return;

        _dragStart = e.GetPosition(button);
        _dragCard = card;
    }

    private void OnCardMouseMove(object sender, MouseEventArgs e)
    {
        if (_viewModel?.IsOrdering != true || _dragCard is null || _dragStart is not Point start ||
            sender is not Button button)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            ClearDragState();
            return;
        }

        Point position = e.GetPosition(button);
        if (Math.Abs(position.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        CollectionCard dragged = _dragCard;
        ClearDragState();
        var data = new DataObject(typeof(CollectionCard), dragged);
        button.Opacity = 0.45;
        BeginDrag();
        try
        {
            DragDrop.DoDragDrop(button, data, DragDropEffects.Move);
        }
        finally
        {
            button.Opacity = 1;
            ClearDropIndicator();
            EndDrag();
        }
    }

    /// <summary>Marca el inicio de un arrastre: las tarjetas no se rehacen hasta que termine.</summary>
    internal void BeginDrag() => _dragging = true;

    /// <summary>Termina el arrastre y aplica el cambio de tarjetas que se aplazó mientras duró.</summary>
    internal void EndDrag()
    {
        _dragging = false;
        if (!_rebuildPending)
            return;

        _rebuildPending = false;
        Rebuild();
    }

    private void OnCardDragOver(object sender, DragEventArgs e)
    {
        if (_viewModel?.IsOrdering != true || sender is not Button target ||
            target.Content is not CollectionCard || !e.Data.GetDataPresent(typeof(CollectionCard)))
        {
            e.Effects = DragDropEffects.None;
            ClearDropIndicator();
            e.Handled = true;
            return;
        }

        e.Effects = DragDropEffects.Move;
        ShowDropIndicator(target, e.GetPosition(target).X > target.ActualWidth / 2);
        e.Handled = true;
    }

    private void OnCardDragLeave(object sender, DragEventArgs e)
    {
        if (ReferenceEquals(sender, _dropTarget))
            ClearDropIndicator();
    }

    private void OnCardDrop(object sender, DragEventArgs e)
    {
        ClearDropIndicator();
        if (sender is not Button target || target.Content is not CollectionCard targetCard ||
            e.Data.GetData(typeof(CollectionCard)) is not CollectionCard dragged)
            return;

        bool after = e.GetPosition(target).X > target.ActualWidth / 2;
        e.Handled = true;
        DropCard(dragged, targetCard, after);
    }

    /// <summary>
    /// Suelta la tarjeta arrastrada delante o detrás de la destino. La busca por ruta y no por
    /// referencia: una vista previa cargada durante el arrastre sustituye el objeto de la tarjeta.
    /// </summary>
    internal bool DropCard(CollectionCard dragged, CollectionCard target, bool after)
    {
        if (_viewModel?.IsOrdering != true)
            return false;

        int from = IndexOfPath(dragged.Path);
        int targetIndex = IndexOfPath(target.Path);
        if (from < 0 || targetIndex < 0)
            return false;

        int to = DropIndex(from, targetIndex, after);
        if (to == from)
            return false;

        _viewModel.MoveCollectionCommand.Execute((_viewModel.Cards[from], to));
        return true;
    }

    /// <summary>Posición final al soltar delante o detrás de la tarjeta destino.</summary>
    internal static int DropIndex(int from, int targetIndex, bool after)
    {
        int insertion = targetIndex + (after ? 1 : 0);
        return insertion > from ? insertion - 1 : insertion;
    }

    /// <summary>Índice de la colección con esa ruta en el orden actual; -1 si ya no está.</summary>
    internal int IndexOfPath(string path)
    {
        if (_viewModel is null)
            return -1;

        string normalized = Path.GetFullPath(path);
        for (int i = 0; i < _viewModel.Cards.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(_viewModel.Cards[i].Path), normalized,
                    StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private void ShowDropIndicator(Button target, bool after)
    {
        if (ReferenceEquals(_dropTarget, target) && _dropAfter == after)
            return;

        ClearDropIndicator();
        _dropTarget = target;
        _dropAfter = after;
        target.BorderBrush = (Brush)FindResource("Argos.Brush.Accent");
        target.BorderThickness = after ? new Thickness(0, 0, 3, 0) : new Thickness(3, 0, 0, 0);
    }

    private void ClearDropIndicator()
    {
        if (_dropTarget is null)
            return;

        _dropTarget.ClearValue(Control.BorderBrushProperty);
        _dropTarget.ClearValue(Control.BorderThicknessProperty);
        _dropTarget = null;
        _dropAfter = false;
    }

    private void ClearDragState()
    {
        _dragStart = null;
        _dragCard = null;
        ClearDropIndicator();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _viewModel?.IsOrdering != true)
            return;

        ClearDragState();
        _viewModel.IsOrdering = false;
        e.Handled = true;
    }

    /// <summary>Con Alt y una flecha horizontal, mueve la tarjeta que tiene el foco.</summary>
    internal bool HandleOrderingKey(Key key, Key systemKey, bool alt)
    {
        if (_viewModel?.IsOrdering != true || !alt)
            return false;

        Key effective = key == Key.System ? systemKey : key;
        int direction = effective switch
        {
            Key.Left => -1,
            Key.Right => 1,
            _ => 0,
        };
        return direction != 0 && MoveFocusedCard(direction);
    }

    /// <summary>Mueve la tarjeta enfocada una posición; false si no hay tarjeta o ya está en el borde.</summary>
    internal bool MoveFocusedCard(int direction)
    {
        if (_viewModel?.IsOrdering != true || direction == 0)
            return false;

        int index = FocusedCardIndex();
        int target = index + direction;
        if (index < 0 || target < 0 || target >= _viewModel.Cards.Count)
            return false;

        CollectionCard card = _viewModel.Cards[index];
        _focusCardPath = Path.GetFullPath(card.Path);
        _viewModel.MoveCollectionCommand.Execute((card, target));
        FocusPendingCard();
        return true;
    }

    private int FocusedCardIndex()
    {
        if (Keyboard.FocusedElement is DependencyObject focused)
        {
            int index = CardIndexOf(focused);
            if (index >= 0)
                return index;
        }

        return CardIndexOf(FocusManager.GetFocusedElement(this) as DependencyObject);
    }

    private int CardIndexOf(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is Button { Content: CollectionCard card })
                return IndexOfPath(card.Path);

            element = element is Visual
                ? VisualTreeHelper.GetParent(element)
                : LogicalTreeHelper.GetParent(element);
        }
        return -1;
    }

    private void FocusPendingCard()
    {
        if (_focusCardPath is null)
            return;

        string path = _focusCardPath;
        _focusCardPath = null;
        int index = IndexOfPath(path);
        if (index >= 0 && index < CardsPanel.Children.Count &&
            CardsPanel.Children[index] is Button button)
            button.Focus();
    }

    private object BuildAddContent()
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

        var glyph = new TextBlock
        {
            Text = "\uE710",
            FontFamily = (FontFamily)FindResource("Argos.Font.Icons"),
            FontSize = 32,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "Argos.Brush.AccentText");
        panel.Children.Add(glyph);

        var title = new TextBlock { Text = "Añadir colección", Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        title.SetResourceReference(StyleProperty, "Argos.Text.BodyStrong");
        panel.Children.Add(title);

        var hint = new TextBlock { Text = "Elige una carpeta con fotos", Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        hint.SetResourceReference(StyleProperty, "Argos.Text.Caption");
        panel.Children.Add(hint);

        return panel;
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not CollectionCard card ||
            _viewModel is null || _viewModel.IsOrdering || !card.Available)
            return;

        var menu = new ContextMenu();

        var open = new MenuItem { Header = "Abrir" };
        open.Click += async (_, _) => await _viewModel.OpenCommand.ExecuteAsync(card);

        var rename = new MenuItem { Header = "Renombrar…" };
        rename.Click += (_, _) => _viewModel.RenameCommand.Execute(card);

        menu.Items.Add(open);
        menu.Items.Add(rename);

        var negatives = new MenuItem
        {
            Header = "Colección de negativos",
            IsCheckable = true,
            IsChecked = CollectionIdentity.ReadNegatives(card.Path),
            ToolTip = "Cada subcarpeta de primer nivel es un carrete de Almendros.",
        };
        negatives.Click += (_, _) => _viewModel.ToggleNegativesCommand.Execute(card);
        menu.Items.Add(negatives);

        // La portada vive en la colección: con «Solo lectura» no se ofrece cambiarla.
        if (!card.ReadOnly)
        {
            var changeCover = new MenuItem { Header = "Cambiar foto de portada…" };
            changeCover.Click += (_, _) => _viewModel.ChangeCoverCommand.Execute(card);
            menu.Items.Add(changeCover);

            if (card.HasCustomCover)
            {
                var removeCover = new MenuItem { Header = "Quitar foto de portada" };
                removeCover.Click += (_, _) => _viewModel.RemoveCoverCommand.Execute(card);
                menu.Items.Add(removeCover);
            }
        }

        var remove = new MenuItem { Header = "Quitar de la lista" };
        remove.Click += (_, _) => _viewModel.RemoveCommand.Execute(card);

        menu.Items.Add(new Separator());
        menu.Items.Add(remove);
        ButtonMenu.Open(menu, button);
    }

    /// <summary>La casilla «Solo lectura» no debe abrir la colección: el clic se queda en la tarjeta.</summary>
    private void OnReadOnlyChipClick(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        SettingsRequested?.Invoke(this, EventArgs.Empty);
}
