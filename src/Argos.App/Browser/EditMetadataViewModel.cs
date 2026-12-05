using System.Diagnostics;
using System.Globalization;
using Argos.App.Shell;
using Argos.Core.Dates;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Browser;

/// <summary>Forma de fijar la fecha nueva desde el diálogo «Editar metadatos».</summary>
public enum DateEditMode
{
    /// <summary>Dejar la fecha que ya tienen las fotos.</summary>
    Keep,

    /// <summary>Guardar solo el año, con el convenio de la colección (1 de enero).</summary>
    Year,

    /// <summary>Guardar día, mes, año y, si se indica, la hora.</summary>
    Exact,
}

/// <summary>
/// Diálogo «Editar metadatos» (tareas 61 y 62): cambia la fecha de una selección de fotos en lote,
/// con una sola entrada de deshacer, y avisa a <see cref="MetadataSyncHost"/> para escribirla en
/// los ficheros.
/// </summary>
public partial class EditMetadataViewModel : ObservableObject
{
    private static readonly CultureInfo Spanish = new("es-ES");
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private const int MinimumYear = 1826;

    private readonly AppServices _services;
    private readonly long[] _photoIds;
    private readonly HashSet<long> _dateIds = new();
    private readonly HashSet<long> _locationIds = new();
    private readonly HashSet<long> _ratingIds = new();
    private readonly HashSet<long> _rawDateIds = new();
    private readonly HashSet<long> _rawLocationIds = new();
    private readonly HashSet<long> _unwritableDateIds = new();
    private readonly HashSet<long> _unwritableLocationIds = new();
    private readonly HashSet<long> _unreadLocationIds = new();
    private readonly Task _eraseInfoLoad;

    /// <summary>Crea el formulario para las fotos indicadas.</summary>
    public EditMetadataViewModel(AppServices services, IReadOnlyList<long> photoIds)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ArgumentNullException.ThrowIfNull(photoIds);

        _photoIds = photoIds.Distinct().ToArray();
        if (_photoIds.Length == 0)
            throw new ArgumentException("Hace falta al menos una foto para editar sus metadatos.", nameof(photoIds));

        Title = _photoIds.Length == 1
            ? "Editar metadatos · 1 foto"
            : $"Editar metadatos · {_photoIds.Length} fotos";
        FooterText = _photoIds.Length == 1
            ? "Se escribirá en 1 foto (EXIF/XMP), con copia de seguridad previa."
            : $"Se escribirá en {_photoIds.Length} fotos (EXIF/XMP), con copia de seguridad previa.";
        Warning = _services.Metadata?.Warning;

        LoadCurrentDates();
        _eraseInfoLoad = LoadEraseInfoAsync();
        RefreshValidation();
    }

    /// <summary>Espera a que termine de contar qué datos tienen las fotos; lo usan las pruebas.</summary>
    public Task WaitForEraseInfoAsync() => _eraseInfoLoad;

    /// <summary>Título de la ventana.</summary>
    public string Title { get; }

    /// <summary>Número de fotos que se van a editar.</summary>
    public int PhotoCount => _photoIds.Length;

    /// <summary>El botón «Borrar metadatos…» se puede usar.</summary>
    public bool CanEraseMetadata =>
        _services.Session is { ReadOnly: false } &&
        _services.Metadata is { HasExifTool: true };

    /// <summary>Motivo por el que no se puede borrar, o null si se puede.</summary>
    public string? EraseUnavailableReason
    {
        get
        {
            if (_services.Session is null)
                return "No hay ninguna colección abierta.";
            if (_services.Session.ReadOnly)
                return "La colección está en solo lectura: no se pueden borrar metadatos de los ficheros.";
            if (_services.Metadata is null || !_services.Metadata.HasExifTool)
                return "No encuentro ExifTool: no se pueden borrar metadatos de los ficheros. Indica su ruta en Ajustes.";
            return null;
        }
    }

    /// <summary>La ventana está en la vista «Borrar metadatos».</summary>
    [ObservableProperty]
    private bool isEraseView;

    /// <summary>La ventana está en la vista «Editar metadatos».</summary>
    public bool IsEditView => !IsEraseView;

    /// <summary>Ya se ha confirmado una vez: toca escribir «sí».</summary>
    [ObservableProperty]
    private bool isSecondConfirmation;

    /// <summary>Texto de la segunda confirmación.</summary>
    [ObservableProperty]
    private string eraseConfirmText = string.Empty;

    /// <summary>Hay un borrado en marcha.</summary>
    [ObservableProperty]
    private bool isErasing;

    /// <summary>Avance del borrado, de 0 a 100.</summary>
    [ObservableProperty]
    private double eraseProgress;

    /// <summary>Borrar la fecha.</summary>
    [ObservableProperty]
    private bool eraseDate;

    /// <summary>Borrar la ubicación.</summary>
    [ObservableProperty]
    private bool eraseLocation;

    /// <summary>Borrar la valoración.</summary>
    [ObservableProperty]
    private bool eraseRating;

    /// <summary>Se está contando qué datos tienen las fotos.</summary>
    [ObservableProperty]
    private bool isCountingErase = true;

    /// <summary>Motivo por el que no se pudo contar qué datos tienen las fotos, o null.</summary>
    [ObservableProperty]
    private string? eraseLoadError;

    /// <summary>Hay un motivo que enseñar junto a las casillas.</summary>
    public bool HasEraseLoadError => !string.IsNullOrEmpty(EraseLoadError);

    /// <summary>Fotos cuya fecha se puede borrar.</summary>
    public int DateCount => _dateIds.Count;

    /// <summary>Fotos cuya ubicación se puede borrar.</summary>
    public int LocationCount => _locationIds.Count;

    /// <summary>Fotos con algo que borrar en la valoración.</summary>
    public int RatingCount => _ratingIds.Count;

    /// <summary>Etiqueta de la casilla de fecha.</summary>
    public string DateLabel => IsCountingErase
        ? "Fecha · Contando…"
        : $"Fecha · {CountOf(DateCount)} de {CountOf(PhotoCount)}";

    /// <summary>Etiqueta de la casilla de ubicación.</summary>
    public string LocationLabel => IsCountingErase
        ? "Ubicación · Contando…"
        : $"Ubicación · {CountOf(LocationCount)} de {CountOf(PhotoCount)}";

    /// <summary>Etiqueta de la casilla de valoración.</summary>
    public string RatingLabel => IsCountingErase
        ? "Valoración · Contando…"
        : $"Valoración · {CountOf(RatingCount)} de {CountOf(PhotoCount)}";

    /// <summary>Motivo por el que algunas fotos conservan la fecha, o null.</summary>
    public string? RawDateNote => IsCountingErase ? null : DateNote();

    /// <summary>Hay un motivo que enseñar para la fecha.</summary>
    public bool HasRawDateNote => RawDateNote is not null;

    /// <summary>Motivo por el que algunas fotos conservan la ubicación, o null.</summary>
    public string? RawLocationNote => IsCountingErase ? null : LocationNote();

    /// <summary>Hay un motivo que enseñar para la ubicación.</summary>
    public bool HasRawLocationNote => RawLocationNote is not null;

    /// <summary>La casilla de fecha tiene fotos que borrar.</summary>
    public bool CanEraseDate => !IsCountingErase && DateCount > 0;

    /// <summary>La casilla de ubicación tiene fotos que borrar.</summary>
    public bool CanEraseLocation => !IsCountingErase && LocationCount > 0;

    /// <summary>La casilla de valoración tiene fotos que borrar.</summary>
    public bool CanEraseRating => !IsCountingErase && RatingCount > 0;

    /// <summary>Hay algo seleccionado que borrar.</summary>
    public bool HasSomethingToErase => !IsCountingErase && EraseTargetCount > 0;

    /// <summary>Número de fotos que se tocarán con los grupos marcados.</summary>
    public int EraseTargetCount
    {
        get
        {
            var targets = new HashSet<long>();
            if (EraseDate)
                targets.UnionWith(_dateIds);
            if (EraseLocation)
                targets.UnionWith(_locationIds);
            if (EraseRating)
                targets.UnionWith(_ratingIds);
            return targets.Count;
        }
    }

    /// <summary>Resumen de la vista de borrado.</summary>
    public string EraseSummary =>
        $"Se borrará en el fichero de {CountOf(EraseTargetCount)}, con copia de seguridad previa. " +
        "Los píxeles no se tocan.";

    /// <summary>Se puede pasar a la primera confirmación.</summary>
    public bool CanErase => !IsErasing && HasSomethingToErase;

    /// <summary>El texto es «sí» (o «si»), que es lo único que enciende el botón final.</summary>
    public bool IsEraseConfirmed
    {
        get
        {
            string value = EraseConfirmText.Trim().ToLowerInvariant();
            return value is "si" or "sí";
        }
    }

    /// <summary>El botón «Borrar definitivamente» se puede usar.</summary>
    public bool CanEraseDefinitely =>
        !IsErasing && IsSecondConfirmation && HasSomethingToErase && IsEraseConfirmed;

    /// <summary>Fecha actual de la selección, ya formateada para el usuario.</summary>
    public string CurrentDateText { get; private set; } = "Sin fecha";

    /// <summary>Pie con el número de fotos y el recordatorio del respaldo.</summary>
    public string FooterText { get; }

    /// <summary>Aviso de que no hay ExifTool, o null.</summary>
    public string? Warning { get; }

    /// <summary>Hay un aviso que enseñar.</summary>
    public bool HasWarning => !string.IsNullOrEmpty(Warning);

    /// <summary>Opción de fecha elegida.</summary>
    [ObservableProperty]
    private DateEditMode mode;

    /// <summary>Año de la opción «Solo el año».</summary>
    [ObservableProperty]
    private string yearText = string.Empty;

    /// <summary>Día de la opción «Fecha exacta».</summary>
    [ObservableProperty]
    private string exactDay = string.Empty;

    /// <summary>Mes de la opción «Fecha exacta».</summary>
    [ObservableProperty]
    private string exactMonth = string.Empty;

    /// <summary>Año de la opción «Fecha exacta».</summary>
    [ObservableProperty]
    private string exactYear = string.Empty;

    /// <summary>Hora opcional de la opción «Fecha exacta», en formato hh:mm.</summary>
    [ObservableProperty]
    private string exactTime = string.Empty;

    /// <summary>Mensaje de validación en línea, o null si la opción es válida.</summary>
    [ObservableProperty]
    private string? validationMessage;

    /// <summary>Error al escribir en la base.</summary>
    [ObservableProperty]
    private string? saveError;

    /// <summary>Hay un error de base que enseñar.</summary>
    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    /// <summary>La opción elegida se puede guardar.</summary>
    public bool IsValid => ValidationMessage is null;

    /// <summary>Opción «No cambiar la fecha».</summary>
    public bool IsKeepDate
    {
        get => Mode == DateEditMode.Keep;
        set
        {
            if (value)
                Mode = DateEditMode.Keep;
        }
    }

    /// <summary>Opción «Solo el año».</summary>
    public bool IsOnlyYear
    {
        get => Mode == DateEditMode.Year;
        set
        {
            if (value)
                Mode = DateEditMode.Year;
        }
    }

    /// <summary>Opción «Fecha exacta».</summary>
    public bool IsExactDate
    {
        get => Mode == DateEditMode.Exact;
        set
        {
            if (value)
                Mode = DateEditMode.Exact;
        }
    }

    /// <summary>La ventana debe cerrarse: se ha guardado (o no había nada que cambiar).</summary>
    public event EventHandler? Saved;

    /// <summary>Abre la vista «Borrar metadatos» si la colección y ExifTool lo permiten.</summary>
    [RelayCommand(CanExecute = nameof(CanEraseMetadata))]
    private void OpenErase()
    {
        IsSecondConfirmation = false;
        EraseConfirmText = string.Empty;
        EraseProgress = 0;
        IsEraseView = true;
        RefreshEraseCommandStates();
    }

    /// <summary>Vuelve a la vista de edición sin borrar nada.</summary>
    [RelayCommand]
    private void CloseErase()
    {
        if (IsErasing)
            return;

        IsSecondConfirmation = false;
        EraseConfirmText = string.Empty;
        IsEraseView = false;
        RefreshEraseCommandStates();
    }

    /// <summary>Primera confirmación del borrado; true si el usuario dijo «Sí».</summary>
    public bool ConfirmErase()
    {
        if (IsErasing || !HasSomethingToErase)
            return false;

        string message =
            $"Se borrarán estos grupos: {DescribeSelectedGroups()}. " +
            $"Se escribirá en el fichero de {CountOf(EraseTargetCount)}, con copia de seguridad previa. " +
            "Los píxeles no se tocan.";
        bool confirmed = _services.Dialogs.Confirm("Borrar metadatos", message,
            confirmText: "Sí", danger: true, cancelText: "No");
        if (!confirmed)
            return false;

        IsSecondConfirmation = true;
        RefreshEraseCommandStates();
        return true;
    }

    /// <summary>Ejecuta el borrado tras la segunda confirmación; true si se intentó.</summary>
    public async Task<bool> EraseAsync()
    {
        if (IsErasing || !CanEraseDefinitely)
            return false;

        IReadOnlyCollection<MetadataGroup> groups = SelectedGroups();
        MetadataSyncHost? metadata = _services.Metadata;
        if (groups.Count == 0 || metadata is null)
            return false;

        IsErasing = true;
        EraseProgress = 0;
        RefreshEraseCommandStates();
        try
        {
            var progress = new Progress<MetadataEraseProgress>(value =>
            {
                EraseProgress = value.Total > 0 ? value.Done * 100.0 / value.Total : 0;
            });
            MetadataEraseSummary summary = await BackgroundTask.OffUiAsync(
                _services.Dispatcher,
                () => metadata.EraseMetadataAsync(_photoIds, groups, progress, CancellationToken.None))
                .ConfigureAwait(true);

            if (summary.ChangedPhotoIds.Count > 0)
                _services.RaisePhotosChanged(summary.ChangedPhotoIds);

            string message =
                $"Borrado en {summary.Deleted} fotos; {summary.Failed} no se pudieron escribir.";
            if (!string.IsNullOrEmpty(summary.FirstError))
                message += $"\nPrimer motivo: {summary.FirstError}";

            Saved?.Invoke(this, EventArgs.Empty);
            _services.Dialogs.ShowInfo("Borrar metadatos", message);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo borrar los metadatos de las fotos: {ex.Message}");
            _services.Dialogs.ShowError("Borrar metadatos",
                $"No se han podido borrar los metadatos: {ex.Message}");
            return false;
        }
        finally
        {
            IsErasing = false;
            RefreshEraseCommandStates();
        }
    }

    [RelayCommand(CanExecute = nameof(CanErase))]
    private Task Erase() => Task.FromResult(ConfirmErase());

    [RelayCommand(CanExecute = nameof(CanEraseDefinitely))]
    private Task EraseDefinitely() => EraseAsync();

    /// <summary>Guarda la fecha elegida; true si se aplicó (o no había cambio).</summary>
    public async Task<bool> SaveAsync()
    {
        if (!IsValid || _services.Session is not { ReadOnly: false } session)
            return false;

        SaveError = null;
        if (Mode == DateEditMode.Keep)
        {
            Saved?.Invoke(this, EventArgs.Empty);
            return true;
        }

        string taken = BuildTaken();
        try
        {
            bool applied = await BackgroundTask.OffUiAsync(_services.Dispatcher, () =>
            {
                if (_services.Session is null || _services.Session.ReadOnly)
                    return false;
                lock (CatalogGate.Lock)
                {
                    session.Db.Catalog.SetTaken(_photoIds, taken);
                }
                return true;
            }).ConfigureAwait(true);

            if (!applied)
            {
                SaveError = "No se ha podido guardar la fecha.";
                return false;
            }
        }
        catch (ReadOnlyCatalogException)
        {
            SaveError = "La colección está en solo lectura: no se ha cambiado nada.";
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo guardar la fecha de las fotos: {ex.Message}");
            SaveError = "No se han podido guardar las fechas. Vuelve a intentarlo; no se ha cambiado nada.";
            return false;
        }

        _services.RaisePhotosChanged(_photoIds);
        Saved?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Comando del botón «Guardar»; se apaga mientras la opción no es válida.</summary>
    [RelayCommand(CanExecute = nameof(IsValid))]
    private Task Save() => SaveAsync();

    partial void OnModeChanged(DateEditMode value)
    {
        OnPropertyChanged(nameof(IsKeepDate));
        OnPropertyChanged(nameof(IsOnlyYear));
        OnPropertyChanged(nameof(IsExactDate));
        SaveError = null;
        RefreshValidation();
    }

    partial void OnYearTextChanged(string value)
    {
        SaveError = null;
        RefreshValidation();
    }

    partial void OnExactDayChanged(string value) => RefreshValidation();

    partial void OnExactMonthChanged(string value) => RefreshValidation();

    partial void OnExactYearChanged(string value) => RefreshValidation();

    partial void OnExactTimeChanged(string value) => RefreshValidation();

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnIsEraseViewChanged(bool value)
    {
        OnPropertyChanged(nameof(IsEditView));
        RefreshEraseCommandStates();
    }

    partial void OnIsSecondConfirmationChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEraseDefinitely));
        EraseDefinitelyCommand.NotifyCanExecuteChanged();
    }

    partial void OnEraseConfirmTextChanged(string value)
    {
        OnPropertyChanged(nameof(IsEraseConfirmed));
        OnPropertyChanged(nameof(CanEraseDefinitely));
        EraseDefinitelyCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsErasingChanged(bool value) => RefreshEraseCommandStates();

    partial void OnIsCountingEraseChanged(bool value)
    {
        OnPropertyChanged(nameof(DateLabel));
        OnPropertyChanged(nameof(LocationLabel));
        OnPropertyChanged(nameof(RatingLabel));
        OnPropertyChanged(nameof(RawDateNote));
        OnPropertyChanged(nameof(HasRawDateNote));
        OnPropertyChanged(nameof(RawLocationNote));
        OnPropertyChanged(nameof(HasRawLocationNote));
        OnPropertyChanged(nameof(CanEraseDate));
        OnPropertyChanged(nameof(CanEraseLocation));
        OnPropertyChanged(nameof(CanEraseRating));
        OnEraseGroupChanged();
    }

    partial void OnEraseLoadErrorChanged(string? value) => OnPropertyChanged(nameof(HasEraseLoadError));

    partial void OnEraseDateChanged(bool value) => OnEraseGroupChanged();

    partial void OnEraseLocationChanged(bool value) => OnEraseGroupChanged();

    partial void OnEraseRatingChanged(bool value) => OnEraseGroupChanged();

    private static string CountOf(int count) => count == 1 ? "1 foto" : $"{count} fotos";

    private static string RawSubject(int count, string data) =>
        count == 1
            ? $"1 foto RAW conserva su {data}: el original no se toca"
            : $"{count} fotos RAW conservan su {data}: el original no se toca";

    private static string UnwritableSubject(int count, string data) =>
        count == 1
            ? $"1 foto sin escritura de metadatos conserva su {data}"
            : $"{count} fotos sin escritura de metadatos conservan su {data}";

    private static string UnreadSubject(int count) =>
        count == 1
            ? "1 foto tiene la ubicación aún sin leer"
            : $"{count} fotos tienen la ubicación aún sin leer";

    private string? DateNote()
    {
        var parts = new List<string>(2);
        if (_rawDateIds.Count > 0)
            parts.Add(RawSubject(_rawDateIds.Count, "fecha"));
        if (_unwritableDateIds.Count > 0)
            parts.Add(UnwritableSubject(_unwritableDateIds.Count, "fecha"));
        return parts.Count == 0 ? null : string.Join(". ", parts);
    }

    private string? LocationNote()
    {
        var parts = new List<string>(3);
        if (_rawLocationIds.Count > 0)
            parts.Add(RawSubject(_rawLocationIds.Count, "ubicación"));
        if (_unwritableLocationIds.Count > 0)
            parts.Add(UnwritableSubject(_unwritableLocationIds.Count, "ubicación"));
        if (_unreadLocationIds.Count > 0)
            parts.Add(UnreadSubject(_unreadLocationIds.Count));
        return parts.Count == 0 ? null : string.Join(". ", parts);
    }

    private async Task LoadEraseInfoAsync()
    {
        if (_services.Session is null)
        {
            IsCountingErase = false;
            RefreshEraseInfoProperties();
            return;
        }

        try
        {
            EraseInfo info = await BackgroundTask.OffUiAsync(_services.Dispatcher, ReadEraseInfo)
                .ConfigureAwait(true);

            _dateIds.UnionWith(info.DateIds);
            _locationIds.UnionWith(info.LocationIds);
            _ratingIds.UnionWith(info.RatingIds);
            _rawDateIds.UnionWith(info.RawDateIds);
            _rawLocationIds.UnionWith(info.RawLocationIds);
            _unwritableDateIds.UnionWith(info.UnwritableDateIds);
            _unwritableLocationIds.UnionWith(info.UnwritableLocationIds);
            _unreadLocationIds.UnionWith(info.UnreadLocationIds);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer qué metadatos tienen las fotos: {ex.Message}");
            EraseLoadError = "No puedo leer qué metadatos tienen las fotos. Vuelve a abrir la ventana.";
        }
        finally
        {
            IsCountingErase = false;
            RefreshEraseInfoProperties();
        }
    }

    private EraseInfo ReadEraseInfo()
    {
        IReadOnlyDictionary<long, Photo> photos;
        IReadOnlyDictionary<long, PhotoMetadataPresence> presence;
        lock (CatalogGate.Lock)
        {
            photos = _services.Session!.Db.Catalog.GetPhotosByIds(_photoIds);
            presence = _services.Session.Db.Catalog.GetMetadataPresence(_photoIds);
        }

        var info = new EraseInfo();
        foreach (long id in _photoIds)
        {
            if (!photos.TryGetValue(id, out Photo? photo) ||
                !presence.TryGetValue(id, out PhotoMetadataPresence? state))
            {
                continue;
            }

            MetadataEraseBlock block = MetadataEraseRules.BlockFor(photo.FileName);
            if (state.HasDate)
            {
                if (block == MetadataEraseBlock.Raw)
                    info.RawDateIds.Add(id);
                else if (block == MetadataEraseBlock.Unwritable)
                    info.UnwritableDateIds.Add(id);
                else
                    info.DateIds.Add(id);
            }

            if (state.HasLocation)
            {
                if (block == MetadataEraseBlock.Raw)
                    info.RawLocationIds.Add(id);
                else if (block == MetadataEraseBlock.Unwritable)
                    info.UnwritableLocationIds.Add(id);
                else
                    info.LocationIds.Add(id);
            }
            else if (state.GpsUnread && block == MetadataEraseBlock.None)
            {
                info.UnreadLocationIds.Add(id);
            }

            if (state.HasRating)
                info.RatingIds.Add(id);
        }

        return info;
    }

    private void RefreshEraseInfoProperties()
    {
        OnPropertyChanged(nameof(DateCount));
        OnPropertyChanged(nameof(LocationCount));
        OnPropertyChanged(nameof(RatingCount));
        OnPropertyChanged(nameof(DateLabel));
        OnPropertyChanged(nameof(LocationLabel));
        OnPropertyChanged(nameof(RatingLabel));
        OnPropertyChanged(nameof(RawDateNote));
        OnPropertyChanged(nameof(HasRawDateNote));
        OnPropertyChanged(nameof(RawLocationNote));
        OnPropertyChanged(nameof(HasRawLocationNote));
        OnPropertyChanged(nameof(CanEraseDate));
        OnPropertyChanged(nameof(CanEraseLocation));
        OnPropertyChanged(nameof(CanEraseRating));
        OnPropertyChanged(nameof(CanEraseMetadata));
        OnPropertyChanged(nameof(EraseUnavailableReason));
        OnEraseGroupChanged();
        OpenEraseCommand.NotifyCanExecuteChanged();
    }

    private void OnEraseGroupChanged()
    {
        OnPropertyChanged(nameof(EraseTargetCount));
        OnPropertyChanged(nameof(HasSomethingToErase));
        OnPropertyChanged(nameof(EraseSummary));
        OnPropertyChanged(nameof(CanErase));
        OnPropertyChanged(nameof(CanEraseDefinitely));
        RefreshEraseCommandStates();
    }

    private void RefreshEraseCommandStates()
    {
        EraseCommand.NotifyCanExecuteChanged();
        EraseDefinitelyCommand.NotifyCanExecuteChanged();
    }

    private IReadOnlyCollection<MetadataGroup> SelectedGroups()
    {
        var groups = new List<MetadataGroup>(3);
        if (EraseDate && _dateIds.Count > 0)
            groups.Add(MetadataGroup.Date);
        if (EraseLocation && _locationIds.Count > 0)
            groups.Add(MetadataGroup.Location);
        if (EraseRating && _ratingIds.Count > 0)
            groups.Add(MetadataGroup.Rating);
        return groups;
    }

    private string DescribeSelectedGroups()
    {
        var parts = new List<string>(3);
        if (EraseDate && _dateIds.Count > 0)
            parts.Add($"Fecha ({CountOf(_dateIds.Count)} de {CountOf(PhotoCount)})");
        if (EraseLocation && _locationIds.Count > 0)
            parts.Add($"Ubicación ({CountOf(_locationIds.Count)} de {CountOf(PhotoCount)})");
        if (EraseRating && _ratingIds.Count > 0)
            parts.Add($"Valoración ({CountOf(_ratingIds.Count)} de {CountOf(PhotoCount)})");
        return string.Join(", ", parts);
    }

    private void LoadCurrentDates()
    {
        string?[] taken = ReadTakens();
        var parsed = new List<DateTime>();
        foreach (string? value in taken)
        {
            if (EffectiveDate.TryParseTaken(value, out DateTime date))
                parsed.Add(date);
        }

        bool allNull = taken.All(string.IsNullOrWhiteSpace);
        // Una fecha ilegible no se toma por común: el diálogo la trata como fechas distintas.
        bool allSame = !allNull && parsed.Count == taken.Length
            && taken.All(value => string.Equals(value, taken[0], StringComparison.Ordinal));

        if (allSame)
        {
            CurrentDateText = FormatTaken(taken[0]!);
            FillFrom(parsed[0]);
            YearText = parsed[0].Year.ToString("D4", Invariant);
            Mode = DateEditMode.Year;
            return;
        }

        if (allNull)
        {
            CurrentDateText = "Sin fecha";
            Mode = DateEditMode.Year;
            return;
        }

        DateTime oldest = parsed.Count > 0 ? parsed.Min() : DateTime.MinValue;
        DateTime newest = parsed.Count > 0 ? parsed.Max() : DateTime.MinValue;
        CurrentDateText = parsed.Count > 0
            ? $"Varias fechas (la más antigua {FormatTaken(oldest.ToString("O", Invariant))} " +
              $"la más reciente {FormatTaken(newest.ToString("O", Invariant))})"
            : "Varias fechas";
        Mode = DateEditMode.Keep;
    }

    private string?[] ReadTakens()
    {
        if (_services.Session is null)
            return new string?[_photoIds.Length];

        try
        {
            lock (CatalogGate.Lock)
            {
                IReadOnlyDictionary<long, string?> dates = _services.Session.Db.Catalog.GetTakenByIds(_photoIds);
                return _photoIds.Select(id => dates.GetValueOrDefault(id)).ToArray();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer las fechas de las fotos: {ex.Message}");
            return new string?[_photoIds.Length];
        }
    }

    private void FillFrom(DateTime date)
    {
        ExactDay = date.Day.ToString(Invariant);
        ExactMonth = date.Month.ToString(Invariant);
        ExactYear = date.Year.ToString("D4", Invariant);
        ExactTime = date.TimeOfDay == TimeSpan.Zero ? string.Empty : date.ToString("HH:mm", Invariant);
    }

    private void RefreshValidation()
    {
        ValidationMessage = Mode switch
        {
            DateEditMode.Keep => null,
            DateEditMode.Year => ValidateYear(YearText),
            DateEditMode.Exact => ValidateExact(),
            _ => "Elige una opción de fecha.",
        };

        OnPropertyChanged(nameof(IsValid));
        SaveCommand.NotifyCanExecuteChanged();
    }

    private static string? ValidateYear(string text)
    {
        string value = text.Trim();
        if (value.Length != 4 || !int.TryParse(value, NumberStyles.None, Invariant, out int year)
            || year < MinimumYear || year > DateTime.Now.Year)
        {
            return $"Escribe un año de cuatro cifras entre {MinimumYear} y {DateTime.Now.Year}.";
        }

        return null;
    }

    private string? ValidateExact()
    {
        if (!TryParseNumber(ExactDay, out int day) || !TryParseNumber(ExactMonth, out int month)
            || !TryParseNumber(ExactYear, out int year) || ExactYear.Trim().Length != 4)
        {
            return "Escribe el día, el mes y el año con cuatro cifras.";
        }

        if (year < MinimumYear || year > DateTime.Now.Year)
            return $"Escribe un año entre {MinimumYear} y {DateTime.Now.Year}.";

        if (month is < 1 or > 12)
            return "Escribe un mes entre 1 y 12.";

        if (day < 1 || day > DateTime.DaysInMonth(year, month))
            return "Ese día no existe en el mes indicado.";

        string time = ExactTime.Trim();
        if (time.Length == 0)
            return null;

        if (!TimeOnly.TryParseExact(time, ["H:mm", "HH:mm"], Invariant, DateTimeStyles.None, out _))
            return "Escribe la hora como hh:mm (por ejemplo, 14:30) o déjala vacía.";

        return null;
    }

    private static bool TryParseNumber(string text, out int value) =>
        int.TryParse(text.Trim(), NumberStyles.None, Invariant, out value);

    private string BuildTaken()
    {
        if (Mode == DateEditMode.Year)
        {
            int year = int.Parse(YearText.Trim(), Invariant);
            return new DateTime(year, 1, 1, 0, 0, 0).ToString("yyyy-MM-ddTHH:mm:ss", Invariant);
        }

        _ = TryParseNumber(ExactDay, out int day);
        _ = TryParseNumber(ExactMonth, out int month);
        _ = TryParseNumber(ExactYear, out int exactYear);
        TimeOnly time = TimeOnly.MinValue;
        if (ExactTime.Trim().Length > 0)
            _ = TimeOnly.TryParseExact(ExactTime.Trim(), ["H:mm", "HH:mm"], Invariant, DateTimeStyles.None, out time);

        return new DateTime(exactYear, month, day, time.Hour, time.Minute, 0)
            .ToString("yyyy-MM-ddTHH:mm:ss", Invariant);
    }

    private static string FormatTaken(string taken)
    {
        if (EffectiveDate.FromTaken(taken) is not { } effective)
            return "Sin fecha";

        if (effective.Precision == DatePrecision.Year)
            return effective.ToText(Spanish)!;

        return EffectiveDate.TryParseTaken(taken, out DateTime date)
            ? date.ToString("d 'de' MMMM 'de' yyyy, HH:mm", Spanish)
            : effective.ToText(Spanish)!;
    }

    private sealed class EraseInfo
    {
        public HashSet<long> DateIds { get; } = new();
        public HashSet<long> LocationIds { get; } = new();
        public HashSet<long> RatingIds { get; } = new();
        public HashSet<long> RawDateIds { get; } = new();
        public HashSet<long> RawLocationIds { get; } = new();
        public HashSet<long> UnwritableDateIds { get; } = new();
        public HashSet<long> UnwritableLocationIds { get; } = new();
        public HashSet<long> UnreadLocationIds { get; } = new();
    }
}
