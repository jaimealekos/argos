using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Argos.App.Audio;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.Core.Audio;
using Argos.Core.Queries;

namespace Argos.App.AudioNotes;

/// <summary>
/// Pantalla Notas de audio: lista agrupable a la izquierda y la
/// foto de la nota con el reproductor compartido a la derecha.
/// </summary>
public partial class AudioNotesView : UserControl, IScreenActivation, IDisposable
{
    private const string SplitterKey = "audioNotes.left";

    private readonly AppServices _services;
    private readonly AudioNotesViewModel _viewModel;
    private double _restoreLeftWidth = 460;
    private bool _storyFullScreen;

    /// <summary>Crea la pantalla sobre una colección abierta.</summary>
    public AudioNotesView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        InitializeComponent();
        _viewModel = new AudioNotesViewModel(services);
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        DataContext = _viewModel;

        double? stored = services.ViewState.GetDivider(SplitterKey);
        if (stored is > 0)
            LeftColumn.Width = new GridLength(stored.Value);

        Loaded += OnLoaded;
        Unloaded += (_, _) => _viewModel.Audio.Dispose();
    }

    /// <summary>ViewModel de la pantalla; la barra de búsqueda superior lo usa para filtrar.</summary>
    public AudioNotesViewModel ViewModel => _viewModel;

    /// <inheritdoc />
    public void OnActivated() => _ = BackgroundTask.GuardAsync(ConsumeNavigationAsync, _services,
        "No se pudo abrir la nota", "La nota pedida no se ha podido abrir");

    private void OnLoaded(object sender, RoutedEventArgs e) =>
        _ = BackgroundTask.GuardAsync(async () =>
        {
            await _viewModel.ReloadAsync();
            await ConsumeNavigationAsync();
        }, _services, "No se pudieron cargar las notas", "Las notas de audio no se han podido cargar");

    private async Task ConsumeNavigationAsync()
    {
        AudioNotesNavigation? request = _services.Navigation.TakePendingAudioNotes();
        if (request is null)
            return;
        await _viewModel.ApplyNavigationAsync(request);
    }

    private void OnRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AudioNoteListItem row })
            return;

        // La fila no toma el foco por sí sola: sin esto Supr, las flechas e Intro irían al buscador,
        // a un filtro o al reproductor, donde estuviera el foco antes.
        Focus();
        if (e.ClickCount >= 2)
        {
            _viewModel.PlayRow(row);
        }
        else
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            _viewModel.SelectRow(row, ctrl, shift);
        }

        e.Handled = true;
    }

    /// <summary>
    /// Doble clic en la miniatura: abre la foto en Carpetas. El clic simple sigue hasta
    /// la fila, que la selecciona; en el resto de la fila el doble clic reproduce.
    /// </summary>
    private void OnThumbnailMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || sender is not FrameworkElement { Tag: AudioNoteListItem row })
            return;

        _viewModel.OpenInBrowser(row);
        e.Handled = true;
    }

    private void OnForgetMissingClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AudioNoteListItem row })
            _ = _viewModel.ForgetMissingAsync(row);
    }

    private void OnRetryTranscriptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AudioNoteListItem row })
            _viewModel.RetryTranscription(row);
    }

    private void OnRowRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AudioNoteListItem row } target)
            return;

        Focus();
        // El clic derecho sobre una fila ya seleccionada conserva la selección múltiple.
        _viewModel.SelectForContextMenu(row);
        int count = _viewModel.RowsForAction().Count;
        var menu = new ContextMenu { PlacementTarget = target };
        menu.Items.Add(RowMenuItem("Reproducir", () => _viewModel.PlayRow(row)));
        menu.Items.Add(RowMenuItem("Abrir la foto en Carpetas",
            () => _viewModel.OpenInBrowser(row)));
        menu.Items.Add(RowMenuItem(count > 1 ? $"Marcar {count} como escuchadas" : "Marcar como escuchada",
            () => _ = _viewModel.MarkListenedAsync(_viewModel.RowsForAction())));
        if (row.IsMissingFile)
            menu.Items.Add(RowMenuItem("Quitar de la lista", () => _ = _viewModel.ForgetMissingAsync(row)));
        menu.Items.Add(new Separator());
        menu.Items.Add(RowMenuItem(count > 1 ? $"Borrar {count} notas" : "Borrar",
            () => _ = _viewModel.DeleteSelectedAsync()));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static MenuItem RowMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private async void OnExportGroupClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AudioNotesGroup group })
            return;

        string? target = _services.Dialogs.PickFolder("Exportar el grupo de notas");
        if (target is null)
            return;

        await _viewModel.ExportGroupAsync(group, target, CancellationToken.None);
    }

    private async void OnExportSelectionClick(object sender, RoutedEventArgs e)
    {
        IReadOnlyList<AudioNoteListItem> rows = _viewModel.RowsForAction();
        if (rows.Count == 0)
            return;

        string? target = _services.Dialogs.PickFolder("Exportar la selección de notas");
        if (target is null)
            return;

        await _viewModel.ExportSelectionAsync(rows, target, CancellationToken.None);
    }

    private void OnMoveSelectionClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.RowsForAction().Count == 0)
            return;

        var dialog = new MoveNoteDialog(_services, currentPhotoId: 0) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.SelectedPhotoId is long photoId)
            _ = _viewModel.MoveSelectedToAsync(photoId);
    }

    private void OnCancelExportClick(object sender, RoutedEventArgs e) => _viewModel.CancelExport();

    private void OnFullScreenStoryClick(object sender, RoutedEventArgs e) =>
        SetStoryFullScreen(!_storyFullScreen);

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AudioNotesViewModel.IsStory) && !_viewModel.IsStory)
            SetStoryFullScreen(false);
    }

    /// <summary>Pasa el relato a pantalla completa dentro de la pantalla, con el reproductor debajo.</summary>
    private void SetStoryFullScreen(bool fullScreen)
    {
        if (fullScreen == _storyFullScreen)
            return;

        if (fullScreen)
        {
            _restoreLeftWidth = LeftColumn.ActualWidth > 0 ? LeftColumn.ActualWidth : _restoreLeftWidth;
            LeftColumn.MinWidth = 0;
            LeftColumn.Width = new GridLength(0);
            LeftPane.Visibility = Visibility.Collapsed;
            PaneSplitter.Visibility = Visibility.Collapsed;
            Grid.SetColumn(RightPane, 0);
            Grid.SetColumnSpan(RightPane, 3);
            StoryFullScreenButton.Content = "Salir de pantalla completa (F)";
        }
        else
        {
            LeftColumn.MinWidth = 420;
            LeftColumn.Width = new GridLength(_restoreLeftWidth);
            LeftPane.Visibility = Visibility.Visible;
            PaneSplitter.Visibility = Visibility.Visible;
            Grid.SetColumn(RightPane, 2);
            Grid.SetColumnSpan(RightPane, 1);
            StoryFullScreenButton.Content = "Pantalla completa (F)";
        }

        _storyFullScreen = fullScreen;
    }

    private void OnAssignOrphanClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: OrphanAudioFile orphan })
            return;

        var dialog = new MoveNoteDialog(_services, currentPhotoId: 0) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() == true && dialog.SelectedPhotoId is long photoId)
            _ = _viewModel.AssignOrphanAsync(orphan, photoId);
    }

    private void OnPlayOrphanClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrphanAudioFile orphan })
            _viewModel.PlayOrphan(orphan);
    }

    private void OnDeleteOrphanClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: OrphanAudioFile orphan })
            _ = _viewModel.DeleteOrphanAsync(orphan);
    }

    private void OnOrphanMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || sender is not FrameworkElement { Tag: OrphanAudioFile orphan })
            return;

        _viewModel.PlayOrphan(orphan);
        e.Handled = true;
    }

    private void OnUnlistenedCountClick(object sender, RoutedEventArgs e) => _viewModel.OnlyUnlistened = true;

    private void OnPendingCountClick(object sender, RoutedEventArgs e) => _viewModel.OnlyPending = true;

    private void OnSplitterDragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        if (LeftColumn.ActualWidth > 0)
            _services.ViewState.SetDivider(SplitterKey, LeftColumn.ActualWidth);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Con el foco en un campo, Supr borra texto (o la fecha) y no la nota seleccionada.
        if (IsTextInputFocused())
            return;

        // Supr dentro del reproductor borra las notas seleccionadas en él, no las de la lista
        // de la pantalla.
        if (e.Key == Key.Delete && AudioStripControl.IsNotesListFocused)
            return;

        switch (e.Key)
        {
            case Key.Escape when _viewModel.IsStory:
                _viewModel.StopStory();
                SetStoryFullScreen(false);
                e.Handled = true;
                break;
            case Key.Escape when _storyFullScreen:
                SetStoryFullScreen(false);
                e.Handled = true;
                break;
            case Key.F when _viewModel.IsStory:
                SetStoryFullScreen(!_storyFullScreen);
                e.Handled = true;
                break;
            case Key.Space:
                if (_viewModel.SelectedRow is { } selected &&
                    _viewModel.Audio.CurrentRow?.RecordingId != selected.RecordingId)
                {
                    _viewModel.PlayRow(selected);
                }
                else
                {
                    _viewModel.Audio.Playback.Toggle();
                }

                e.Handled = true;
                break;
            case Key.Enter:
                if (_viewModel.SelectedRow is { } row)
                {
                    _viewModel.PlayRow(row);
                    e.Handled = true;
                }
                break;
            case Key.Down:
                MoveSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                MoveSelection(-1);
                e.Handled = true;
                break;
            case Key.Delete:
                _ = _viewModel.DeleteSelectedAsync();
                e.Handled = true;
                break;
        }
    }

    private static bool IsTextInputFocused() =>
        Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
            or PasswordBox
            or ComboBox
            or DatePicker;

    private void MoveSelection(int delta)
    {
        IReadOnlyList<AudioNoteListItem> rows = _viewModel.Notes;
        if (rows.Count == 0)
            return;

        int index = _viewModel.SelectedRow is { } current
            ? rows.ToList().IndexOf(current)
            : -1;
        if (index < 0)
            index = 0;
        else
            index = Math.Clamp(index + delta, 0, rows.Count - 1);
        _viewModel.SelectRow(rows[index], ctrl: false, shift: false);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Dispose();
    }
}
