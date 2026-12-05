using System.Globalization;
using System.IO;
using Argos.App.Browser;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.Core.Audio;
using CoreAudioNotes = Argos.Core.Audio.AudioNotes;
using Argos.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Audio;

/// <summary>Una fila de la lista de notas del reproductor.</summary>
public sealed partial class AudioNoteRow : ObservableObject
{
    /// <summary>Crea la fila a partir de la nota.</summary>
    /// <param name="note">Nota de Core.</param>
    /// <param name="number">Posición de la nota en la foto, desde 1.</param>
    /// <param name="fileExists">El fichero de audio existe (se comprueba fuera del hilo de interfaz).</param>
    public AudioNoteRow(AudioNote note, int number = 1, bool fileExists = true)
    {
        Note = note ?? throw new ArgumentNullException(nameof(note));
        Number = number;
        // Sin fichero o sin duración no hay nada que oír ni dibujar (tarea 130).
        IsMissing = !fileExists || note.Recording.DurationMs <= 0;
        Stamp = DateTimeOffset.FromUnixTimeSeconds(note.Recording.CreatedUtc).LocalDateTime
            .ToString(CoreAudioNotes.StampFormat, CultureInfo.InvariantCulture);
        DurationText = IsMissing ? "sin audio" : FormatDuration(TimeSpan.FromMilliseconds(note.Recording.DurationMs));
    }

    /// <summary>Nota de Core.</summary>
    public AudioNote Note { get; }

    /// <summary>Identificador de la fila de `recordings`.</summary>
    public long RecordingId => Note.Recording.Id;

    /// <summary>Posición de la nota en la lista de la foto, desde 1 (no el id de la base).</summary>
    public int Number { get; }

    /// <summary>Falta el fichero de audio o está vacío: no se reproduce ni se dibuja.</summary>
    public bool IsMissing { get; }

    /// <summary>Título o la marca de tiempo por defecto.</summary>
    public string Title => string.IsNullOrWhiteSpace(Note.Recording.Title) ? Stamp : Note.Recording.Title!;

    /// <summary>Marca `yyyy-MM-dd HH:mm:ss`.</summary>
    public string Stamp { get; }

    /// <summary>Duración «m:ss», o «sin audio» si falta el fichero.</summary>
    public string DurationText { get; }

    /// <summary>Está sin escuchar.</summary>
    public bool IsUnlistened => !IsMissing && Note.Recording.ListenedUtc is null;

    /// <summary>Es la nota cargada en el reproductor.</summary>
    [ObservableProperty]
    private bool isCurrent;

    /// <summary>Está seleccionada para las acciones en lote (tarea 152).</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>Forma de onda en miniatura, si ya se cargó.</summary>
    [ObservableProperty]
    private WaveformPeaks? peaks;

    /// <summary>Formatea una duración como «m:ss» o «h:mm:ss».</summary>
    public static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        return duration.TotalHours >= 1
            ? duration.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : duration.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }
}

/// <summary>Una línea del texto transcrito.</summary>
public sealed partial class TranscriptSegmentRow : ObservableObject
{
    /// <summary>Crea la fila con sus tiempos y su texto.</summary>
    public TranscriptSegmentRow(int index, TranscriptSegment segment)
    {
        Index = index;
        StartMs = segment.StartMs;
        EndMs = segment.EndMs;
        Text = segment.Text;
    }

    /// <summary>Índice de la línea.</summary>
    public int Index { get; }

    /// <summary>Comienzo en milisegundos.</summary>
    public int StartMs { get; }

    /// <summary>Final en milisegundos.</summary>
    public int EndMs { get; }

    /// <summary>Texto de la línea.</summary>
    public string Text { get; }

    /// <summary>Es la línea que suena ahora.</summary>
    [ObservableProperty]
    private bool isCurrent;
}

/// <summary>
/// Reproductor de notas de audio (docs/modulos/notas-reproductor.md §3 y §4): cabecera, onda,
/// controles, lista de notas y texto transcrito. Comparte la reproducción con el resto de la
/// aplicación a través de <see cref="AudioPlayback"/>.
/// </summary>
public sealed partial class AudioStripViewModel : ObservableObject, IDisposable
{
    /// <summary>Salto de los botones de retroceder y avanzar.</summary>
    public const int SkipSeconds = 10;

    private readonly AppServices _services;
    private readonly AudioPlayback _playback;
    private readonly CoreAudioNotes? _audioNotes;
    private readonly List<AudioNoteRow> _selectedRows = new();
    private AudioNoteRow? _selectionAnchor;
    private bool _disposed;
    private long? _photoId;

    /// <summary>Crea el reproductor sobre el estado compartido.</summary>
    public AudioStripViewModel(AppServices services, AudioPlayback playback)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _playback = playback ?? throw new ArgumentNullException(nameof(playback));
        _playback.PropertyChanged += OnPlaybackChanged;
        _playback.Ended += OnPlaybackEnded;
        _audioNotes = services.AudioNotes;
        if (_audioNotes is not null)
            _audioNotes.Changed += OnAudioNotesChanged;
        _services.Interview.PropertyChanged += OnInterviewChanged;
        TranscriptionStatus = services.TranscriptionStatus;
        if (TranscriptionStatus is not null)
            TranscriptionStatus.Changed += OnTranscriptionChanged;
    }

    /// <summary>Despachador de la interfaz; null en pruebas sin WPF. Inyectable.</summary>
    internal System.Windows.Threading.Dispatcher? Dispatcher { get; set; }
        = System.Windows.Application.Current?.Dispatcher;

    /// <summary>Pruebas: sustituye la lectura de ondas del disco.</summary>
    internal Func<AudioNote, Task<WaveformPeaks?>>? PeaksLoader { get; set; }

    /// <summary>Comprueba si existe el fichero de una nota; las pruebas lo sustituyen.</summary>
    internal Func<string, bool> FileExists { get; set; } = File.Exists;

    /// <summary>Estado vivo de la cola de transcripción, o null mientras no esté conectada.</summary>
    public ITranscriptionStatus? TranscriptionStatus { get; set; }

    /// <summary>Notas de la foto mostrada.</summary>
    [ObservableProperty]
    private IReadOnlyList<AudioNoteRow> notes = Array.Empty<AudioNoteRow>();

    /// <summary>Nota cargada, o null.</summary>
    [ObservableProperty]
    private AudioNoteRow? currentRow;

    /// <summary>Onda de la nota cargada.</summary>
    [ObservableProperty]
    private WaveformPeaks? peaks;

    /// <summary>Se está calculando la onda.</summary>
    [ObservableProperty]
    private bool isLoadingWaveform;

    /// <summary>Posición actual.</summary>
    [ObservableProperty]
    private TimeSpan position;

    /// <summary>Duración de la nota cargada.</summary>
    [ObservableProperty]
    private TimeSpan duration;

    /// <summary>Se está reproduciendo.</summary>
    [ObservableProperty]
    private bool isPlaying;

    /// <summary>El texto transcrito está desplegado.</summary>
    [ObservableProperty]
    private bool isTranscriptOpen;

    /// <summary>Estado guardado de la transcripción.</summary>
    [ObservableProperty]
    private TranscriptState transcriptState = TranscriptState.Pending;

    /// <summary>Líneas del texto transcrito.</summary>
    [ObservableProperty]
    private IReadOnlyList<TranscriptSegmentRow> transcriptSegments = Array.Empty<TranscriptSegmentRow>();

    /// <summary>Línea que suena, o −1.</summary>
    [ObservableProperty]
    private int currentSegmentIndex = -1;

    /// <summary>Se está editando el título en línea.</summary>
    [ObservableProperty]
    private bool isEditingTitle;

    /// <summary>Texto del campo de título mientras se edita.</summary>
    [ObservableProperty]
    private string editTitle = string.Empty;

    /// <summary>Hay notas en la foto.</summary>
    public bool HasNotes => Notes.Count > 0;

    /// <summary>La foto tiene más de una nota: se pinta la lista.</summary>
    public bool HasMultiple => Notes.Count > 1;

    /// <summary>«1 / 3» con varias notas, o «N seleccionadas» con dos o más seleccionadas.</summary>
    public string IndexText => SelectedRows.Count > 1
        ? $"{SelectedRows.Count} seleccionadas"
        : !HasMultiple || CurrentRow is null
            ? string.Empty
            : $"{Notes.ToList().IndexOf(CurrentRow) + 1} / {Notes.Count}";

    /// <summary>Filas seleccionadas, en el orden de la lista.</summary>
    public IReadOnlyList<AudioNoteRow> SelectedRows => _selectedRows;

    /// <summary>Filas sobre las que actúan el menú y Supr: las seleccionadas o, si no hay, la actual.</summary>
    public IReadOnlyList<AudioNoteRow> ActionRows => SelectedRows.Count > 0
        ? SelectedRows
        : CurrentRow is { } current && current.Note.Recording.PhotoId == _photoId
            ? new[] { current }
            : Array.Empty<AudioNoteRow>();

    /// <summary>Título de la nota cargada o su marca.</summary>
    public string CurrentTitle => CurrentRow?.Title ?? "Sin notas";

    /// <summary>Marca de tiempo cuando hay título encima.</summary>
    public string CurrentStamp => CurrentRow is { } row && !string.IsNullOrWhiteSpace(row.Note.Recording.Title)
        ? row.Stamp
        : string.Empty;

    /// <summary>Hay título propio (la marca se pinta al lado).</summary>
    public bool HasTitle => CurrentStamp.Length > 0;

    /// <summary>Posición como «1:23».</summary>
    public string PositionText => AudioNoteRow.FormatDuration(Position);

    /// <summary>Duración como «4:05».</summary>
    public string DurationText => AudioNoteRow.FormatDuration(Duration);

    /// <summary>Velocidad como «1×», «1,25×»…</summary>
    public string SpeedText => _playback.Speed.ToString("0.##", CultureInfo.GetCultureInfo("es-ES")) + "×";

    /// <summary>Glifo del botón principal: reproducir o pausa.</summary>
    public string PlayGlyph => IsPlaying ? "\uE769" : "\uE768";

    /// <summary>La colección no admite escrituras.</summary>
    public bool IsReadOnly => _services.Session is null || _services.Session.ReadOnly;

    /// <summary>Se está grabando una entrevista de la foto mostrada.</summary>
    public bool IsRecordingNow =>
        _services.Interview.IsRecording
        && CurrentRow is { } row
        && string.Equals(_services.Interview.CurrentPhotoRelPath, row.Note.PhotoRelPath, StringComparison.OrdinalIgnoreCase);

    /// <summary>«Grabando ahora · 1:23» de la foto que se ve.</summary>
    public string RecordingNowText => IsRecordingNow
        ? $"Grabando ahora · {_services.Interview.ElapsedText}"
        : string.Empty;

    /// <summary>Se puede partir la nota: hay un segundo de margen en los dos extremos.</summary>
    public bool CanSplit => CurrentRow is not null && !IsReadOnly &&
        Position > TimeSpan.FromSeconds(1) && Position < Duration - TimeSpan.FromSeconds(1);

    /// <summary>Se puede unir con la siguiente de la foto.</summary>
    public bool CanMerge => CurrentRow is not null && !IsReadOnly &&
        Notes.ToList().IndexOf(CurrentRow) is int index && index >= 0 && index < Notes.Count - 1;

    /// <summary>Se pueden unir todas las notas seleccionadas (dos o más).</summary>
    public bool CanMergeAll => ActionRows.Count >= 2 && !IsReadOnly;

    /// <summary>Nota cargada en Core, o null.</summary>
    public AudioNote? CurrentNote => CurrentRow?.Note;

    /// <summary>Reproductor compartido; la onda le pide los saltos.</summary>
    public AudioPlayback Playback => _playback;

    /// <summary>Estado compartido de la aplicación, para los diálogos del menú.</summary>
    public AppServices Services => _services;

    /// <summary>Carga la primera nota de una foto. La anterior se para con fundido.</summary>
    public async Task OpenPhoto(long photoId, bool playFirst = false, long? seekSegmentRecordingId = null, int? seekMs = null)
    {
        if (_disposed)
            return;

        if (_photoId != photoId)
        {
            _playback.Stop();
            _photoId = photoId;
            // Mientras carga la foto nueva, la selección de la anterior no vale para Supr ni el menú.
            _selectedRows.Clear();
            ApplySelection();
        }

        IReadOnlyList<AudioNoteRow> source = await LoadNotesAsync(photoId).ConfigureAwait(true);
        // Al pasar rápido de foto, una carga vieja que termina tarde no pisa la de la foto actual
        // (tarea 138).
        if (_disposed || _photoId != photoId)
            return;

        Notes = source;
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasMultiple));
        if (Notes.Count == 0)
        {
            _playback.Clear();
            CurrentRow = null;
            Peaks = null;
            TranscriptSegments = Array.Empty<TranscriptSegmentRow>();
            // Sin notas no queda estado de transcripción de la foto anterior (tarea 131).
            TranscriptState = TranscriptState.Pending;
            OnPropertyChanged(nameof(TranscriptStatusText));
            OnPropertyChanged(nameof(HasSegments));
            OnPropertyChanged(nameof(HasTranscript));
            OnPropertyChanged(nameof(CanRetry));
            OnPropertyChanged(nameof(CurrentTitle));
            OnPropertyChanged(nameof(CurrentStamp));
            OnPropertyChanged(nameof(HasTitle));
            OnPropertyChanged(nameof(IsRecordingNow));
            OnPropertyChanged(nameof(RecordingNowText));
            ResetSelectionToCurrent();
            return;
        }

        // Se abre la primera nota que se puede oír; las vacías se ven en la lista sin abrirse solas.
        AudioNoteRow first = seekSegmentRecordingId is long id
            ? Notes.FirstOrDefault(row => row.RecordingId == id) ?? FirstPlayable()
            : FirstPlayable();
        OpenRow(first, playFirst);
        ResetSelectionToCurrent();
        if (seekMs is int start)
            _playback.Seek(TimeSpan.FromMilliseconds(start));
        if (seekSegmentRecordingId is not null)
            IsTranscriptOpen = true;
    }

    /// <summary>
    /// Aplica un clic en una fila: sin modificador la selecciona y la abre; con Ctrl añade o quita
    /// sin cambiar la nota que suena; con Mayús toma el rango desde el ancla.
    /// </summary>
    public void SelectRow(AudioNoteRow row, bool ctrl, bool shift)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (shift && _selectionAnchor is { } anchor)
        {
            int from = Notes.ToList().IndexOf(anchor);
            int to = Notes.ToList().IndexOf(row);
            if (from >= 0 && to >= 0)
            {
                _selectedRows.Clear();
                for (int index = Math.Min(from, to); index <= Math.Max(from, to); index++)
                    _selectedRows.Add(Notes[index]);
                ApplySelection();
                return;
            }
        }

        if (ctrl)
        {
            if (!_selectedRows.Remove(row))
                _selectedRows.Add(row);
            _selectionAnchor = row;
            ApplySelection();
            return;
        }

        SelectOnlyRow(row);
        OpenRow(row, play: false);
    }

    /// <summary>Selecciona solo esa fila sin abrirla (clic derecho).</summary>
    public void SelectOnlyRow(AudioNoteRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        _selectedRows.Clear();
        _selectedRows.Add(row);
        _selectionAnchor = row;
        ApplySelection();
    }

    /// <summary>Selecciona todas las notas de la foto (Ctrl+A).</summary>
    public void SelectAll()
    {
        _selectedRows.Clear();
        _selectedRows.AddRange(Notes);
        _selectionAnchor = Notes.Count > 0 ? Notes[^1] : null;
        ApplySelection();
    }

    /// <summary>Deja seleccionada solo la nota actual (Esc).</summary>
    public void SelectOnlyCurrent()
    {
        _selectedRows.Clear();
        if (CurrentRow is { } row)
            _selectedRows.Add(row);
        _selectionAnchor = CurrentRow;
        ApplySelection();
    }

    private void ResetSelectionToCurrent() => SelectOnlyCurrent();

    private void ApplySelection()
    {
        List<AudioNoteRow> order = Notes.ToList();
        _selectedRows.Sort((left, right) => order.IndexOf(left).CompareTo(order.IndexOf(right)));
        foreach (AudioNoteRow item in Notes)
            item.IsSelected = _selectedRows.Contains(item);
        OnPropertyChanged(nameof(SelectedRows));
        OnPropertyChanged(nameof(ActionRows));
        OnPropertyChanged(nameof(IndexText));
        OnPropertyChanged(nameof(CanMergeAll));
    }

    private AudioNoteRow FirstPlayable() => Notes.FirstOrDefault(row => !row.IsMissing) ?? Notes[0];

    /// <summary>Lee las notas y comprueba sus ficheros fuera del hilo de interfaz (pueden estar en red).</summary>
    private Task<IReadOnlyList<AudioNoteRow>> LoadNotesAsync(long photoId) =>
        BackgroundTask.OffUiAsync<IReadOnlyList<AudioNoteRow>>(Dispatcher, () =>
        {
            IReadOnlyList<AudioNote> notes = _services.AudioNotes?.ForPhoto(photoId) ?? Array.Empty<AudioNote>();
            return notes.Select((note, index) =>
                new AudioNoteRow(note, index + 1, FileExists(note.AbsolutePath))).ToArray();
        });

    /// <summary>Abre una nota de la lista; doble clic reproduce.</summary>
    [RelayCommand]
    private void OpenNote(AudioNoteRow? row) => OpenRow(row ?? Notes.FirstOrDefault(), play: false);

    /// <summary>Reproduce una nota de la lista desde el principio.</summary>
    public void PlayRow(AudioNoteRow row) => OpenRow(row, play: true);

    /// <summary>
    /// Con una sola nota seleccionada que no es la abierta, la abre (sin reproducir) para que las
    /// acciones del menú que usan la nota actual (título, partir, unir) actúen sobre ella.
    /// </summary>
    public void OpenSingleActionRow()
    {
        if (ActionRows is [var row] && !ReferenceEquals(row, CurrentRow))
        {
            OpenRow(row, play: false);
            ResetSelectionToCurrent();
        }
    }

    private void OpenRow(AudioNoteRow? row, bool play)
    {
        if (row is null)
            return;

        foreach (AudioNoteRow item in Notes)
            item.IsCurrent = ReferenceEquals(item, row);
        CurrentRow = row;
        int index = Notes.ToList().IndexOf(row);
        _playback.Queue = index >= 0
            ? Notes.Skip(index + 1).Where(note => !note.IsMissing).Select(note => note.Note).ToArray()
            : Array.Empty<AudioNote>();
        // Una nota sin audio se selecciona pero no se abre: el reproductor avisaría con un diálogo.
        if (row.IsMissing)
            _playback.Clear();
        else
            _playback.Open(row.Note, play);
        Position = TimeSpan.Zero;
        Duration = TimeSpan.FromMilliseconds(row.Note.Recording.DurationMs);
        IsPlaying = play && !row.IsMissing;
        LoadWaveform(row);
        _ = ReloadTranscript();
        NotifyCurrent();
    }

    /// <summary>Reproduce o pausa.</summary>
    [RelayCommand]
    private void TogglePlay()
    {
        if (CurrentRow is null && Notes.Count > 0)
            OpenRow(Notes[0], play: true);
        else
            _playback.Toggle();
    }

    /// <summary>Retrocede diez segundos.</summary>
    [RelayCommand]
    private void Back() => _playback.SkipBy(TimeSpan.FromSeconds(-SkipSeconds));

    /// <summary>Avanza diez segundos.</summary>
    [RelayCommand]
    private void Forward() => _playback.SkipBy(TimeSpan.FromSeconds(SkipSeconds));

    /// <summary>Rota la velocidad.</summary>
    [RelayCommand]
    private void CycleSpeed()
    {
        _playback.CycleSpeed();
        OnPropertyChanged(nameof(SpeedText));
    }

    /// <summary>Despliega o pliega el texto transcrito.</summary>
    [RelayCommand]
    private void ToggleTranscript()
    {
        IsTranscriptOpen = !IsTranscriptOpen;
        if (IsTranscriptOpen)
            _ = ReloadTranscript();
    }

    /// <summary>Hace sonar la nota abierta desde la posición actual (clic en la onda); nada si no hay nota o le falta el audio.</summary>
    public void PlayCurrent()
    {
        if (CurrentRow is { IsMissing: false } && !IsPlaying)
            _playback.Play();
    }

    /// <summary>Salta al comienzo de una línea del texto.</summary>
    public void SeekToSegment(TranscriptSegmentRow row)
    {
        if (row is not null)
            _playback.Seek(TimeSpan.FromMilliseconds(row.StartMs));
    }

    /// <summary>Empieza a editar el título en línea.</summary>
    public void BeginTitleEdit()
    {
        if (CurrentRow is null || IsReadOnly)
            return;
        EditTitle = CurrentRow.Note.Recording.Title ?? string.Empty;
        IsEditingTitle = true;
    }

    /// <summary>Guarda el título (Intro).</summary>
    public async Task CommitTitle()
    {
        if (!IsEditingTitle || CurrentRow is null)
            return;

        IsEditingTitle = false;
        long recordingId = CurrentRow.RecordingId;
        string title = EditTitle;
        try
        {
            await Task.Run(() => { _services.AudioNotes?.SetTitle(recordingId, title); }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo cambiar el título", ex.Message);
        }
    }

    /// <summary>Cancela la edición (Esc).</summary>
    public void CancelTitle() => IsEditingTitle = false;

    /// <summary>Reintenta la transcripción de la nota fallida.</summary>
    [RelayCommand]
    private void RetryTranscription()
    {
        if (CurrentRow is null || TranscriptionStatus is null)
            return;
        TranscriptionStatus.Retry(CurrentRow.RecordingId);
        _ = ReloadTranscript();
    }

    /// <summary>Vuelve a leer el estado guardado y los segmentos de la nota actual, fuera del hilo de interfaz.</summary>
    public async Task ReloadTranscript()
    {
        if (CurrentRow is not { } row)
            return;

        long recordingId = row.RecordingId;
        (Recording? Recording, IReadOnlyList<TranscriptSegment> Segments)? data =
            await BackgroundTask.OffUiAsync(Dispatcher, () => _services.TryWithDatabase(session =>
            {
                Recording? recording = session.Db.Catalog.GetRecording(recordingId);
                return (recording, session.Db.Catalog.GetTranscriptSegments(recordingId));
            })).ConfigureAwait(true);
        if (_disposed)
            return;

        TranscriptState = data?.Recording?.TranscriptState ?? TranscriptState.Pending;
        IReadOnlyList<TranscriptSegment> segments = data?.Segments ?? Array.Empty<TranscriptSegment>();
        TranscriptSegments = segments.Select((segment, index) => new TranscriptSegmentRow(index, segment)).ToArray();
        CurrentSegmentIndex = -1;
        OnPropertyChanged(nameof(TranscriptStatusText));
        OnPropertyChanged(nameof(HasTranscript));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(HasSegments));
    }

    /// <summary>Texto del estado de la transcripción.</summary>
    public string TranscriptStatusText
    {
        get
        {
            if (CurrentRow is null)
                return string.Empty;
            if (CurrentRow.IsMissing)
                return "Esta nota no tiene audio: el fichero falta o está vacío.";

            long id = CurrentRow.RecordingId;
            TranscriptionLiveState? live = TranscriptionStatus?.LiveStateOf(id);
            if (live == TranscriptionLiveState.Running)
                return $"Transcribiendo… {TranscriptionStatus?.PercentOf(id) ?? 0} %";
            if (live == TranscriptionLiveState.Queued)
                return "En cola";

            return TranscriptState switch
            {
                TranscriptState.Done => string.Empty,
                TranscriptState.NoSpeech => "No se distingue ninguna voz.",
                TranscriptState.Failed => "No se pudo transcribir esta nota.",
                _ => "Pendiente de transcribir.",
            };
        }
    }

    /// <summary>Hay texto que mostrar.</summary>
    public bool HasTranscript => TranscriptSegments.Count > 0;

    /// <summary>Hay líneas transcritas.</summary>
    public bool HasSegments => TranscriptSegments.Count > 0;

    /// <summary>Se puede reintentar una transcripción fallida.</summary>
    public bool CanRetry => CurrentRow is { IsMissing: false } && TranscriptState == TranscriptState.Failed
        && TranscriptionStatus is not null;

    private void LoadWaveform(AudioNoteRow row)
    {
        if (row.IsMissing)
        {
            Peaks = null;
            return;
        }

        if (row.Peaks is not null)
        {
            Peaks = row.Peaks;
            return;
        }

        Peaks = WaveformCache.TryGet(row.Note.AbsolutePath);
        if (Peaks is not null)
        {
            row.Peaks = Peaks;
            return;
        }

        LoadWaveformAsync(row);
    }

    private async void LoadWaveformAsync(AudioNoteRow row)
    {
        IsLoadingWaveform = true;
        try
        {
            WaveformPeaks? peaks = PeaksLoader is not null
                ? await PeaksLoader(row.Note).ConfigureAwait(true)
                : await LoadPeaksAsync(row.Note).ConfigureAwait(true);
            if (peaks is null)
                return;
            WaveformCache.Add(row.Note.AbsolutePath, peaks);
            row.Peaks = peaks;
            if (ReferenceEquals(CurrentRow, row))
                Peaks = peaks;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Sin onda la nota se sigue oyendo: se anota en el log y no se interrumpe con un diálogo
            // (tarea 130).
            System.Diagnostics.Trace.TraceWarning(
                $"La forma de onda de «{Path.GetFileName(row.Note.AbsolutePath)}» no se ha podido calcular: {ex.Message}");
        }
        finally
        {
            IsLoadingWaveform = false;
        }
    }

    private async Task<WaveformPeaks?> LoadPeaksAsync(AudioNote note)
    {
        string audioDir = _services.Session?.AudioDir ?? string.Empty;
        return await BackgroundTask.OffUiAsync(Dispatcher,
            () => WaveformPeaks.GetOrCompute(audioDir, note.AbsolutePath, CancellationToken.None)).ConfigureAwait(true);
    }

    private void OnPlaybackChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AudioPlayback.Position):
                Position = _playback.Position;
                UpdateCurrentSegment();
                OnPropertyChanged(nameof(CanSplit));
                break;
            case nameof(AudioPlayback.Duration):
                Duration = _playback.Duration;
                OnPropertyChanged(nameof(DurationText));
                OnPropertyChanged(nameof(CanSplit));
                break;
            case nameof(AudioPlayback.IsPlaying):
                IsPlaying = _playback.IsPlaying;
                OnPropertyChanged(nameof(PlayGlyph));
                break;
            case nameof(AudioPlayback.Speed):
                OnPropertyChanged(nameof(SpeedText));
                break;
            case nameof(AudioPlayback.Current):
                if (_playback.Current is { } note)
                {
                    AudioNoteRow? row = Notes.FirstOrDefault(item => item.RecordingId == note.Recording.Id);
                    if (row is not null && !ReferenceEquals(row, CurrentRow))
                    {
                        foreach (AudioNoteRow item in Notes)
                            item.IsCurrent = ReferenceEquals(item, row);
                        CurrentRow = row;
                        LoadWaveform(row);
                        _ = ReloadTranscript();
                        NotifyCurrent();
                    }
                }
                break;
        }
    }

    private void OnPlaybackEnded(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(Notes));
    }

    private void OnTranscriptionChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(TranscriptStatusText));
        OnPropertyChanged(nameof(CanRetry));
    }

    private void UpdateCurrentSegment()
    {
        int ms = (int)Position.TotalMilliseconds;
        int index = -1;
        for (int i = 0; i < TranscriptSegments.Count; i++)
        {
            TranscriptSegmentRow segment = TranscriptSegments[i];
            if (ms >= segment.StartMs && ms < segment.EndMs)
            {
                index = i;
                break;
            }
        }

        if (index == CurrentSegmentIndex)
            return;

        if (CurrentSegmentIndex >= 0 && CurrentSegmentIndex < TranscriptSegments.Count)
            TranscriptSegments[CurrentSegmentIndex].IsCurrent = false;
        CurrentSegmentIndex = index;
        if (index >= 0)
            TranscriptSegments[index].IsCurrent = true;
    }

    private void NotifyCurrent()
    {
        OnPropertyChanged(nameof(CurrentTitle));
        OnPropertyChanged(nameof(CurrentStamp));
        OnPropertyChanged(nameof(HasTitle));
        OnPropertyChanged(nameof(IndexText));
        OnPropertyChanged(nameof(PositionText));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(CanSplit));
        OnPropertyChanged(nameof(CanMerge));
        OnPropertyChanged(nameof(TranscriptStatusText));
        OnPropertyChanged(nameof(HasTranscript));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(IsRecordingNow));
        OnPropertyChanged(nameof(RecordingNowText));
    }

    /// <summary>Mueve las notas seleccionadas (o la actual) a otra foto en un solo paso de deshacer.</summary>
    public async Task MoveActionRowsToAsync(long photoId)
    {
        IReadOnlyList<AudioNoteRow> rows = ActionRows;
        if (rows.Count == 0 || IsReadOnly)
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        long source = _photoId ?? rows[0].Note.Recording.PhotoId;
        try
        {
            await BackgroundTask.OffUiAsync(Dispatcher, () =>
            {
                if (ids.Length == 1)
                    _services.AudioNotes?.MoveToPhoto(ids[0], photoId);
                else
                    _services.AudioNotes?.MoveManyToPhoto(ids, photoId);
                return true;
            }).ConfigureAwait(true);
            await OpenPhoto(source).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo mover la nota", ex.Message);
        }
    }

    /// <summary>Parte la nota actual por la posición del cursor; deshacible.</summary>
    public async Task SplitAtCursor()
    {
        if (CurrentRow is not { } row || !CanSplit)
            return;
        long recordingId = row.RecordingId;
        TimeSpan at = Position;
        try
        {
            await BackgroundTask.OffUiAsync(Dispatcher,
                () => _services.AudioNotes?.Split(recordingId, at)).ConfigureAwait(true);
            if (_photoId is long photoId)
                await OpenPhoto(photoId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo partir la nota", ex.Message);
        }
    }

    /// <summary>Une la nota actual con la siguiente de la foto; deshacible.</summary>
    public async Task MergeWithNext()
    {
        if (CurrentRow is not { } row || !CanMerge)
            return;
        long recordingId = row.RecordingId;
        try
        {
            await BackgroundTask.OffUiAsync(Dispatcher,
                () => _services.AudioNotes?.MergeWithNext(recordingId)).ConfigureAwait(true);
            if (_photoId is long photoId)
                await OpenPhoto(photoId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo unir las notas", ex.Message);
        }
    }

    /// <summary>Une todas las notas seleccionadas en una sola; deshacible en un paso.</summary>
    public async Task MergeAllActionRowsAsync()
    {
        IReadOnlyList<AudioNoteRow> rows = ActionRows;
        if (rows.Count < 2 || IsReadOnly)
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        try
        {
            await BackgroundTask.OffUiAsync(Dispatcher,
                () => _services.AudioNotes?.MergeAll(ids)).ConfigureAwait(true);
            if (_photoId is long photoId)
                await OpenPhoto(photoId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo unir las notas", ex.Message);
        }
    }

    /// <summary>Copia la nota actual a una carpeta elegida.</summary>
    public async Task ExportCurrent()
    {
        if (CurrentRow is not { } row)
            return;
        string? target = _services.Dialogs.PickFolder("Exportar la nota");
        if (target is null)
            return;
        long recordingId = row.RecordingId;
        try
        {
            string? path = await BackgroundTask.OffUiAsync(Dispatcher,
                () => _services.AudioNotes?.ExportNote(recordingId, target)).ConfigureAwait(true);
            if (path is null)
                throw new InvalidOperationException("No hay notas de audio en esta colección.");
            _services.Dialogs.Toast($"Nota exportada a «{Path.GetFileName(path)}».");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo exportar la nota", ex.Message);
        }
    }

    /// <summary>Exporta las notas seleccionadas (o la actual); con varias, una a una en la misma carpeta.</summary>
    public async Task ExportActionRowsAsync()
    {
        IReadOnlyList<AudioNoteRow> rows = ActionRows;
        if (rows.Count == 0)
            return;
        if (rows.Count == 1)
        {
            await ExportCurrent().ConfigureAwait(true);
            return;
        }

        string? target = _services.Dialogs.PickFolder("Exportar las notas");
        if (target is null)
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        string[] titles = rows.Select(row => row.Title).ToArray();
        try
        {
            IReadOnlyList<(string Title, string Message)> failures = await BackgroundTask.OffUiAsync(Dispatcher, () =>
            {
                var failed = new List<(string Title, string Message)>();
                CoreAudioNotes? notes = _services.AudioNotes;
                for (int index = 0; index < ids.Length; index++)
                {
                    try
                    {
                        notes?.ExportNote(ids[index], target);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        failed.Add((titles[index], ex.Message));
                    }
                }

                return (IReadOnlyList<(string Title, string Message)>)failed;
            }).ConfigureAwait(true);

            if (failures.Count == 0)
            {
                _services.Dialogs.Toast($"{ids.Length} notas exportadas a «{target}».");
                return;
            }

            _services.Dialogs.ShowError("No puedo exportar algunas notas",
                $"{failures.Count} de {ids.Length} notas no se han podido exportar:\n" +
                string.Join("\n", failures.Select(failure => $"«{failure.Title}»: {failure.Message}")));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo exportar las notas", ex.Message);
        }
    }

    /// <summary>Pone el mismo título a las notas seleccionadas (o a la actual) en un solo paso de deshacer.</summary>
    public async Task SetTitleActionRowsAsync()
    {
        IReadOnlyList<AudioNoteRow> rows = ActionRows;
        if (rows.Count == 0 || IsReadOnly)
            return;

        string? initial = CommonTitle(rows);
        string? title = _services.Dialogs.Prompt(
            rows.Count == 1 ? "Poner título" : $"Poner título a las {rows.Count} notas", "Título de las notas", initial);
        if (title is null)
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        try
        {
            await BackgroundTask.OffUiAsync(Dispatcher, () =>
            {
                _services.AudioNotes?.SetTitleMany(ids, title);
                return true;
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo cambiar el título", ex.Message);
        }
    }

    private static string? CommonTitle(IReadOnlyList<AudioNoteRow> rows)
    {
        string? first = rows[0].Note.Recording.Title;
        if (string.IsNullOrWhiteSpace(first))
            return null;
        return rows.All(row => string.Equals(row.Note.Recording.Title, first, StringComparison.Ordinal))
            ? first
            : null;
    }

    /// <summary>Borra las notas seleccionadas (o la actual) tras la confirmación escrita.</summary>
    public async Task DeleteActionRowsAsync()
    {
        IReadOnlyList<AudioNoteRow> rows = ActionRows;
        if (rows.Count == 0 || IsReadOnly)
            return;

        string? title = rows.Count == 1 ? rows[0].Title : null;
        if (!DeleteConfirmation.Confirm(_services.Dialogs, title, rows.Count))
            return;

        long[] ids = rows.Select(row => row.RecordingId).ToArray();
        try
        {
            await BackgroundTask.OffUiAsync(Dispatcher, () =>
            {
                if (ids.Length == 1)
                    _services.AudioNotes?.Delete(ids[0]);
                else
                    _services.AudioNotes?.DeleteMany(ids);
                return true;
            }).ConfigureAwait(true);
            _services.Dialogs.Toast(ids.Length == 1 ? "Nota borrada." : $"{ids.Length} notas borradas.",
                "Deshacer", () => _services.TryWithDatabase(session => session.Db.Undo.Undo()));
            if (_photoId is long photoId)
                await OpenPhoto(photoId).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo borrar la nota", ex.Message);
        }
    }

    private void OnAudioNotesChanged(object? sender, AudioNotesChangedEventArgs e)
    {
        if (_disposed || _photoId is not long photoId || !e.PhotoIds.Contains(photoId))
            return;

        if (Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
        {
            dispatcher.BeginInvoke(() => OnAudioNotesChanged(sender, e));
            return;
        }

        long? selected = CurrentRow?.RecordingId;
        bool wasPlaying = IsPlaying;
        TimeSpan resumeAt = Position;
        _ = RefreshAfterChangeAsync(photoId, selected, wasPlaying, resumeAt);
    }

    /// <summary>
    /// La foto abierta no tenía notas y acaba de recibir la primera (grabada en la entrevista o
    /// recuperada al deshacer): la vista previa despliega el reproductor (tarea 159).
    /// </summary>
    public event EventHandler? FirstNoteArrived;

    private async Task RefreshAfterChangeAsync(long photoId, long? selected, bool wasPlaying, TimeSpan resumeAt)
    {
        try
        {
            bool hadNotes = HasNotes;
            await OpenPhoto(photoId, playFirst: false, seekSegmentRecordingId: selected).ConfigureAwait(true);
            if (!hadNotes && HasNotes && _photoId == photoId)
                FirstNoteArrived?.Invoke(this, EventArgs.Empty);
            if (selected is long id && CurrentRow?.RecordingId == id && resumeAt > TimeSpan.Zero)
                _playback.Seek(resumeAt);
            if (wasPlaying && CurrentRow is not null)
                _playback.Play();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo actualizar las notas",
                $"La lista de notas no se ha podido refrescar: {ex.Message}");
        }
    }

    private void OnInterviewChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(InterviewController.IsRecording)
            or nameof(InterviewController.ElapsedText)
            or nameof(InterviewController.CurrentPhotoRelPath)))
        {
            return;
        }

        OnPropertyChanged(nameof(IsRecordingNow));
        OnPropertyChanged(nameof(RecordingNowText));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _playback.PropertyChanged -= OnPlaybackChanged;
        _playback.Ended -= OnPlaybackEnded;
        if (_audioNotes is not null)
            _audioNotes.Changed -= OnAudioNotesChanged;
        _services.Interview.PropertyChanged -= OnInterviewChanged;
        if (TranscriptionStatus is not null)
            TranscriptionStatus.Changed -= OnTranscriptionChanged;
    }
}
