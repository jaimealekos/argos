using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Argos.App.Audio;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Model;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Viewer;

/// <summary>
/// Ventana del visor a pantalla completa: teclado y ratón, atajos de etiquetado y enganche entre
/// la vista (zoom, caras, tira) y el <see cref="ViewerViewModel"/>.
/// </summary>
public partial class ViewerWindow : Window
{
    private const double RevealEdge = 120;
    private const double StripHideSeconds = 2;
    private const double WrapNoticeSeconds = 1.5;

    private readonly AppServices _services;
    private readonly ViewerViewModel _viewModel;
    private readonly AudioStripViewModel _audio;
    private readonly DispatcherTimer _zoomTimer;
    private readonly DispatcherTimer _stripTimer;
    private readonly DispatcherTimer _wrapTimer;

    /// <summary>Crea el visor sobre una lista de fotos.</summary>
    public ViewerWindow(AppServices services, ViewerViewModel viewModel, IReadOnlyList<long> photoIds,
        long? highlightFaceId = null, bool addFace = false)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        ArgumentNullException.ThrowIfNull(photoIds);

        InitializeComponent();
        DataContext = viewModel;
        _audio = new AudioStripViewModel(services, services.Playback);
        AudioStripControl.DataContext = _audio;
        UpdateAudioButton();

        Canvas.CanEdit = services.Session is { ReadOnly: false } && services.Settings.OrganizeMode;
        RotateButton.Visibility = Canvas.CanEdit ? Visibility.Visible : Visibility.Collapsed;

        // Modo añadir cara: deja las caras visibles y avisa de cómo dibujar (Mayús + arrastrar).
        if (addFace && Canvas.CanEdit)
        {
            _viewModel.ShowFaces = true;
            _services.Dialogs.Toast("Dibuja la cara nueva con Mayús + arrastrar.");
        }

        Strip.PhotoIds = photoIds;
        try
        {
            Strip.Loader = services.Thumbs;
        }
        catch (InvalidOperationException)
        {
            Strip.Loader = null;
        }

        Strip.PhotoActivated += (_, index) => _viewModel.Index = index;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.WrappedAround += OnWrappedAround;

        Canvas.NavigateRequested += (_, direction) => Navigate(direction);
        Canvas.FullResolutionRequested += (_, _) => _viewModel.RequestFullResolution();

        _zoomTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _zoomTimer.Tick += (_, _) =>
        {
            _zoomTimer.Stop();
            ZoomPill.Visibility = Visibility.Collapsed;
        };

        _stripTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(StripHideSeconds) };
        _stripTimer.Tick += (_, _) =>
        {
            _stripTimer.Stop();
            HideTransientControls();
        };

        _wrapTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(WrapNoticeSeconds) };
        _wrapTimer.Tick += (_, _) =>
        {
            _wrapTimer.Stop();
            WrapPill.Visibility = Visibility.Collapsed;
        };

        Strip.Visibility = Visibility.Collapsed;
        PreviousPlate.Visibility = Visibility.Collapsed;
        NextPlate.Visibility = Visibility.Collapsed;
        PreviewMouseMove += OnViewerMouseMove;
        IsKeyboardFocusWithinChanged += OnKeyboardFocusWithinChanged;

        if (highlightFaceId is long faceId)
            _viewModel.SelectFace(faceId);

        UpdateErrorPanel();
        UpdateInfo();
        SyncAudio();
    }

    /// <summary>Elemento que recibe el foco al mostrarse; el lienzo no consume flechas ni Intro.</summary>
    internal IInputElement FocusTarget => Canvas;

    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.WrappedAround -= OnWrappedAround;
        _zoomTimer.Stop();
        _stripTimer.Stop();
        _wrapTimer.Stop();
        _services.Playback.Stop();
        _audio.Dispose();
        _viewModel.Dispose();
        base.OnClosed(e);
    }

    /// <summary>
    /// Si el foco se pierde dentro del visor activo (un control con foco que se oculta o se
    /// deshabilita), vuelve al lienzo para que las flechas sigan pasando foto.
    /// </summary>
    private void OnKeyboardFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if ((bool)e.NewValue)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible && ViewerKeys.ShouldReclaimFocus(IsActive, Keyboard.FocusedElement))
                Keyboard.Focus(Canvas);
        }));
    }

    private void OnViewerMouseMove(object sender, MouseEventArgs e)
    {
        Point position = e.GetPosition(this);
        if (position.Y >= ActualHeight - RevealEdge)
            Strip.Visibility = Visibility.Visible;

        PreviousPlate.Visibility = position.X <= RevealEdge ? Visibility.Visible : Visibility.Collapsed;
        NextPlate.Visibility = position.X >= ActualWidth - RevealEdge ? Visibility.Visible : Visibility.Collapsed;

        _stripTimer.Stop();
        _stripTimer.Start();
    }

    private void HideTransientControls()
    {
        Strip.Visibility = Visibility.Collapsed;
        PreviousPlate.Visibility = Visibility.Collapsed;
        NextPlate.Visibility = Visibility.Collapsed;
    }

    private void ToggleStrip()
    {
        Strip.Visibility = Strip.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        _stripTimer.Stop();
        _stripTimer.Start();
    }

    private void Navigate(int direction)
    {
        IRelayCommand command = direction < 0 ? _viewModel.PreviousCommand : _viewModel.NextCommand;
        if (command.CanExecute(null))
            command.Execute(null);
    }

    /// <summary>Avisa en el centro de que la lista ha dado la vuelta.</summary>
    private void OnWrappedAround(object? sender, bool toStart)
    {
        WrapText.Text = toStart ? "Vuelta al principio" : "Vuelta al final";
        WrapPill.Visibility = Visibility.Visible;
        _wrapTimer.Stop();
        _wrapTimer.Start();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ViewerViewModel.ImageError):
            case nameof(ViewerViewModel.Image):
                UpdateErrorPanel();
                break;
            case nameof(ViewerViewModel.PhotoId):
                SyncAudio();
                break;
            case nameof(ViewerViewModel.Rating):
            case nameof(ViewerViewModel.Pick):
            case nameof(ViewerViewModel.Color):
                UpdateInfo();
                break;
        }
    }

    private void SyncAudio()
    {
        BackgroundTask.Run(LoadAudioAsync(), _services,
            "No se pudieron cargar las notas de audio", "Las notas de la foto no se han podido cargar");
    }

    private async Task LoadAudioAsync()
    {
        await _audio.OpenPhoto(_viewModel.PhotoId, playFirst: false).ConfigureAwait(true);
        UpdateAudioButton();
        AudioStripControl.Visibility = _audio.HasNotes && AudioStripControl.Visibility == Visibility.Visible
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void UpdateAudioButton()
    {
        AudioButton.Visibility = _audio.HasNotes ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnAudioClick(object sender, RoutedEventArgs e)
    {
        AudioStripControl.Visibility = AudioStripControl.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
        if (AudioStripControl.Visibility == Visibility.Visible)
        {
            BackgroundTask.Run(LoadAudioAsync(), _services,
                "No se pudieron cargar las notas de audio", "Las notas de la foto no se han podido cargar");
        }
        else
        {
            _services.Playback.Stop();
        }

        e.Handled = true;
    }

    private void UpdateErrorPanel()
    {
        bool error = !string.IsNullOrEmpty(_viewModel.ImageError);
        ErrorPanel.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
        if (error)
            ErrorText.Text = _viewModel.ImageError!;
    }

    private void UpdateInfo()
    {
        InfoRating.Text = Stars(_viewModel.Rating);
        InfoPick.Text = Labels.Name(_viewModel.Pick);
        InfoColor.Text = Labels.Name(_viewModel.Color);
    }

    private static string Stars(int rating)
    {
        int filled = Math.Clamp(rating, 0, 5);
        return new string('★', filled) + new string('☆', 5 - filled);
    }

    private void OnManualFaceDrawn(object? sender, NormRect rect) => _viewModel.AddManualFace(rect);

    private void OnFaceMoved(object? sender, FaceMoveEventArgs e) => _viewModel.MoveFace(e.FaceId, e.Rect);

    private void OnFaceInvoked(object? sender, FaceBoxViewModel face)
    {
        if (_viewModel.NameFaceCommand.CanExecute(face))
            _viewModel.NameFaceCommand.Execute(face);
    }

    private void OnZoomChanged(object? sender, double percent)
    {
        ZoomText.Text = $"{percent:0} %";
        ZoomPill.Visibility = Visibility.Visible;
        _zoomTimer.Stop();
        _zoomTimer.Start();
    }

    private void OnToggleFacesClick(object sender, RoutedEventArgs e) =>
        _viewModel.ShowFaces = !_viewModel.ShowFaces;

    private void OnRotateClick(object sender, RoutedEventArgs e)
    {
        bool rotated = _services.TryWithDatabase(session =>
        {
            Photo? photo = session.Db.Catalog.GetPhoto(_viewModel.PhotoId);
            if (photo is null)
                return false;

            int rotation = ((photo.UserRotation + 90) % 360 + 360) % 360;
            session.Db.Catalog.SetUserRotation(new[] { photo.Id }, rotation);
            return true;
        });
        if (!rotated)
            return;

        _services.RaisePhotosChanged(new[] { _viewModel.PhotoId });
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();

        var interview = new MenuItem { Header = "Entrevista" };
        interview.Click += (_, _) => _viewModel.InterviewCommand.Execute(null);
        menu.Items.Add(interview);

        var export = new MenuItem { Header = "Exportar esta foto…" };
        export.Click += (_, _) => MemoryModule.OpenExport(_services, new[] { _viewModel.PhotoId }, _viewModel.Title);
        menu.Items.Add(export);

        // Acciones sobre la cara seleccionada (clic en su rectángulo): quitar el nombre o ignorar.
        if (_viewModel.SelectedFace is { } face)
        {
            menu.Items.Add(new Separator());

            var unassign = new MenuItem { Header = "Quitar el nombre de la cara" };
            unassign.Click += (_, _) =>
            {
                if (_viewModel.UnassignFaceCommand.CanExecute(face))
                    _viewModel.UnassignFaceCommand.Execute(face);
            };
            menu.Items.Add(unassign);

            var ignore = new MenuItem { Header = "Ignorar la cara" };
            ignore.Click += (_, _) =>
            {
                if (_viewModel.IgnoreFaceCommand.CanExecute(face))
                    _viewModel.IgnoreFaceCommand.Execute(face);
            };
            menu.Items.Add(ignore);
        }

        ButtonMenu.Open(menu, MoreButton);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool inTextBox = Keyboard.FocusedElement is TextBoxBase;
        // Teclas propias de la lista de notas (Supr, Ctrl+A, Esc con varias): las atiende la lista.
        if (ViewerKeys.BelongsToNotesList(e.Key, control, AudioStripControl.IsNotesListFocused,
                AudioStripControl.SelectedNotesCount))
            return;

        // Ctrl+R empieza o para la entrevista también desde el visor.
        if (control && e.Key == Key.R && !inTextBox)
        {
            _ = _services.Interview.ToggleAsync();
            e.Handled = true;
            return;
        }

        if (!inTextBox && TryTagging(e.Key))
        {
            e.Handled = true;
            return;
        }

        if (!inTextBox && e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.None)
        {
            OnAudioClick(this, new RoutedEventArgs());
            e.Handled = true;
            return;
        }

        ViewerKeyAction action = ViewerKeys.Resolve(e.Key, _viewModel.SelectedFace is not null, inTextBox, control);
        if (action == ViewerKeyAction.None)
            return;

        // El visor también se abre con Intro desde la rejilla: la repetición de esa misma pulsación
        // no debe cerrarlo nada más abrirse.
        if (e.IsRepeat && e.Key == Key.Enter)
        {
            e.Handled = true;
            return;
        }

        switch (action)
        {
            case ViewerKeyAction.Close:
                _viewModel.CloseCommand.Execute(null);
                break;
            case ViewerKeyAction.Previous:
                _viewModel.PreviousCommand.Execute(null);
                break;
            case ViewerKeyAction.Next:
                _viewModel.NextCommand.Execute(null);
                break;
            case ViewerKeyAction.First:
                _viewModel.FirstCommand.Execute(null);
                break;
            case ViewerKeyAction.Last:
                _viewModel.LastCommand.Execute(null);
                break;
            case ViewerKeyAction.ConfirmFace:
                ConfirmSelectedFace();
                break;
            case ViewerKeyAction.ToggleFaces:
                _viewModel.ShowFaces = !_viewModel.ShowFaces;
                break;
            case ViewerKeyAction.ToggleStrip:
                ToggleStrip();
                break;
            case ViewerKeyAction.ToggleInfo:
                _viewModel.ToggleInfoCommand.Execute(null);
                break;
            case ViewerKeyAction.NameFace:
                NameSelectedFace();
                break;
            case ViewerKeyAction.DeleteFace:
                if (_viewModel.SelectedFace is { } selected)
                    _viewModel.DeleteFaceCommand.Execute(selected);
                break;
            case ViewerKeyAction.Undo:
                Undo();
                break;
            case ViewerKeyAction.Redo:
                Redo();
                break;
            case ViewerKeyAction.ZoomIn:
                Canvas.ZoomIn();
                break;
            case ViewerKeyAction.ZoomOut:
                Canvas.ZoomOut();
                break;
            case ViewerKeyAction.ZoomFit:
                Canvas.FitToWindow();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private bool TryTagging(Key key)
    {
        if (_services.Session is not { ReadOnly: false })
            return false;

        // Mismos atajos que la rejilla: Ctrl+0…5, Alt+0…3, Ctrl+Alt+0…9.
        if (!TaggingShortcuts.TryResolve(key, Keyboard.Modifiers, out TagShortcut shortcut))
            return false;

        long[] ids = { _viewModel.PhotoId };
        if (shortcut.Rating is int stars)
            TaggingCommands.SetRating(_services, ids, stars);
        else if (shortcut.Pick is Pick pick)
            TaggingCommands.SetPick(_services, ids, pick);
        else if (shortcut.Color is ColorLabel color)
            TaggingCommands.SetColor(_services, ids, color);
        return true;
    }

    private void NameSelectedFace()
    {
        if (_viewModel.SelectedFace is { } face && _viewModel.NameFaceCommand.CanExecute(face))
            _viewModel.NameFaceCommand.Execute(face);
    }

    private void ConfirmSelectedFace()
    {
        if (_viewModel.SelectedFace is not { } face)
            return;
        if (_viewModel.ConfirmSuggestionCommand.CanExecute(face))
            _viewModel.ConfirmSuggestionCommand.Execute(face);
        else if (_viewModel.NameFaceCommand.CanExecute(face))
            _viewModel.NameFaceCommand.Execute(face);
    }

    private void Undo()
    {
        if (!_services.TryWithDatabase(session => session.Db.Undo.Undo()))
            return;
        _services.RaisePhotosChanged(new[] { _viewModel.PhotoId });
    }

    private void Redo()
    {
        if (!_services.TryWithDatabase(session => session.Db.Undo.Redo()))
            return;
        _services.RaisePhotosChanged(new[] { _viewModel.PhotoId });
    }
}
