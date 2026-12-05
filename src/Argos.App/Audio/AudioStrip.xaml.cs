using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Argos.Core.Audio;

namespace Argos.App.Audio;

/// <summary>
/// Reproductor completo de notas de audio: engancha los gestos de la onda, la edición del título,
/// la lista de notas y el menú de acciones con el <see cref="AudioStripViewModel"/>.
/// </summary>
public partial class AudioStrip : UserControl
{
    /// <summary>Crea el reproductor.</summary>
    public AudioStrip()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => UpdateTitleEditor();
    }

    private AudioStripViewModel? ViewModel => DataContext as AudioStripViewModel;

    /// <summary>El foco del teclado está dentro de la lista de notas.</summary>
    public bool IsNotesListFocused => NotesList.IsKeyboardFocusWithin;

    /// <summary>Notas seleccionadas en la lista (0 sin reproductor).</summary>
    public int SelectedNotesCount => ViewModel?.SelectedRows.Count ?? 0;

    /// <summary>
    /// Alto mínimo útil: cabecera, onda, controles y, con varias notas, solo la primera; el resto
    /// queda tras la barra de la lista (tarea 141).
    /// </summary>
    public double CompactHeight
    {
        get
        {
            if (NotesList.Visibility != Visibility.Visible)
                return ActualHeight;
            double row = TryFindResource("Argos.Audio.NoteRow") is double height ? height : 0;
            return Compact(ActualHeight, NotesList.ActualHeight, NotesList.Margin.Top, row);
        }
    }

    /// <summary>
    /// Alto del reproductor sin la lista más una fila de nota. Recién mostrado, el reproductor aún
    /// mide 0 mientras la lista conserva su alto anterior: la resta daba negativo y WPF rechazaba el
    /// mínimo de la fila (tarea 146). Nunca baja de 0.
    /// </summary>
    internal static double Compact(double stripHeight, double listHeight, double listTop, double rowHeight) =>
        stripHeight <= 0 ? 0 : Math.Max(0, stripHeight - listHeight + listTop + rowHeight);

    private void OnWaveformSeekRequested(object? sender, TimeSpan position)
    {
        if (ViewModel is { } viewModel)
        {
            viewModel.Position = position;
            viewModel.Playback.Seek(position);
        }
    }

    private void OnWaveformPlayRequested(object? sender, EventArgs e) => ViewModel?.PlayCurrent();

    private void OnTitleMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount < 2 || ViewModel is not { } viewModel)
            return;
        viewModel.BeginTitleEdit();
        UpdateTitleEditor();
        e.Handled = true;
    }

    private void UpdateTitleEditor()
    {
        if (ViewModel is { IsEditingTitle: true })
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                TitleEditor.Focus();
                TitleEditor.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void OnTitleEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;
        if (e.Key == Key.Enter)
        {
            _ = viewModel.CommitTitle();
            TitleText.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            viewModel.CancelTitle();
            TitleText.Focus();
            e.Handled = true;
        }
    }

    private void OnTitleEditorLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ViewModel is { IsEditingTitle: true } viewModel)
            _ = viewModel.CommitTitle();
    }

    private void OnNoteMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AudioNoteRow row } || ViewModel is not { } viewModel)
            return;

        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (e.ClickCount >= 2)
        {
            viewModel.SelectOnlyRow(row);
            viewModel.PlayRow(row);
        }
        else
        {
            viewModel.SelectRow(row, ctrl, shift);
        }

        NotesList.Focus();
        e.Handled = true;
    }

    private void OnNoteRightClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: AudioNoteRow row } target || ViewModel is not { } viewModel)
            return;
        if (!row.IsSelected)
            viewModel.SelectOnlyRow(row);
        NotesList.Focus();
        OpenActionsMenu(viewModel, target, System.Windows.Controls.Primitives.PlacementMode.MousePoint);
        e.Handled = true;
    }

    private void OnNotesListKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } viewModel)
            return;

        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        switch (e.Key)
        {
            case Key.A when control:
                viewModel.SelectAll();
                e.Handled = true;
                break;
            case Key.Escape:
                viewModel.SelectOnlyCurrent();
                e.Handled = true;
                break;
            case Key.Delete:
                _ = viewModel.DeleteActionRowsAsync();
                e.Handled = true;
                break;
        }
    }

    private void OnSegmentMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TranscriptSegmentRow row } && ViewModel is { } viewModel)
            viewModel.SeekToSegment(row);
    }

    private void OnActionsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } viewModel || sender is not FrameworkElement target)
            return;
        OpenActionsMenu(viewModel, target, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    /// <summary>Construye el menú de acciones para el botón «⋯» y para el clic derecho en una fila.</summary>
    private void OpenActionsMenu(AudioStripViewModel viewModel, FrameworkElement target,
        System.Windows.Controls.Primitives.PlacementMode placement)
    {
        bool writable = !viewModel.IsReadOnly;
        string readOnly = "La colección está abierta en solo lectura y no admite cambios.";
        viewModel.OpenSingleActionRow();
        IReadOnlyList<AudioNoteRow> rows = viewModel.ActionRows;
        int count = rows.Count;
        var menu = new ContextMenu { PlacementTarget = target, Placement = placement };

        if (count >= 2)
        {
            AddMultiActions(menu, viewModel, count, writable, readOnly);
        }
        else
        {
            menu.Items.Add(MenuItem("Poner título", () =>
            {
                viewModel.BeginTitleEdit();
                UpdateTitleEditor();
            }, writable, writable ? null : readOnly));
            menu.Items.Add(MenuItem("Mover a otra foto…", () => _ = MoveNotesAsync(viewModel), writable,
                writable ? null : readOnly));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Partir aquí", () => _ = viewModel.SplitAtCursor(), viewModel.CanSplit,
                writable ? "El corte debe quedar a más de un segundo de los extremos." : readOnly));
            menu.Items.Add(MenuItem("Unir con la siguiente", () => _ = viewModel.MergeWithNext(), viewModel.CanMerge,
                writable ? "No hay otra nota después en esta foto." : readOnly));
            menu.Items.Add(MenuItem("Exportar…", () => _ = viewModel.ExportActionRowsAsync(), viewModel.HasNotes,
                viewModel.HasNotes ? null : "No hay ninguna nota que exportar."));
            menu.Items.Add(MenuItem("Borrar", () => _ = viewModel.DeleteActionRowsAsync(),
                writable && viewModel.HasNotes, writable ? "No hay ninguna nota que borrar." : readOnly));
        }

        menu.IsOpen = true;
    }

    private static void AddMultiActions(ContextMenu menu, AudioStripViewModel viewModel, int count,
        bool writable, string readOnly)
    {
        menu.Items.Add(MenuItem($"Poner título a las {count} notas…",
            () => _ = viewModel.SetTitleActionRowsAsync(), writable, writable ? null : readOnly));
        menu.Items.Add(MenuItem($"Mover las {count} notas a otra foto…",
            () => _ = MoveNotesAsync(viewModel), writable, writable ? null : readOnly));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem("Partir aquí", () => { }, enabled: false,
            "Solo se puede partir una nota: selecciona solo una."));
        menu.Items.Add(MenuItem($"Unir todas ({count})", () => _ = viewModel.MergeAllActionRowsAsync(),
            viewModel.CanMergeAll, writable ? null : readOnly));
        menu.Items.Add(MenuItem($"Exportar las {count} notas…",
            () => _ = viewModel.ExportActionRowsAsync(), enabled: true, disabledReason: null));
        menu.Items.Add(MenuItem($"Borrar las {count} notas…",
            () => _ = viewModel.DeleteActionRowsAsync(), writable, writable ? null : readOnly));
    }

    private static async Task MoveNotesAsync(AudioStripViewModel viewModel)
    {
        IReadOnlyList<AudioNoteRow> rows = viewModel.ActionRows;
        if (rows.Count == 0)
            return;

        var dialog = new MoveNoteDialog(viewModel.Services, rows[0].Note.Recording.PhotoId);
        Window? owner = System.Windows.Input.Keyboard.FocusedElement is DependencyObject focused
            ? Window.GetWindow(focused)
            : null;
        dialog.Owner = owner ?? Application.Current?.MainWindow;
        if (dialog.ShowDialog() == true && dialog.SelectedPhotoId is long photoId)
            await viewModel.MoveActionRowsToAsync(photoId).ConfigureAwait(true);
    }

    private static MenuItem MenuItem(string header, Action action, bool enabled, string? disabledReason)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled };
        if (disabledReason is not null)
        {
            item.ToolTip = disabledReason;
            ToolTipService.SetShowOnDisabled(item, true);
        }

        item.Click += (_, _) => action();
        return item;
    }
}
