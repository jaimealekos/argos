using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Argos.App.Memory;
using Argos.App.Shell;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Viewer;

/// <summary>
/// Visor a pantalla completa: navega una lista de fotos, muestra la imagen ajustada con zoom y
/// desplazamiento, las caras superpuestas y permite etiquetarlas con deshacer.
/// </summary>
public partial class ViewerViewModel : ObservableObject, IDisposable
{
    private const int ImageCacheCapacity = 5;
    private const int FallbackScreenLongSide = 2560;
    private const int FullResolution = 0;

    private readonly AppServices _services;
    private readonly IReadOnlyList<long> _photoIds;
    private readonly Dictionary<long, BitmapSource> _imageCache = new();
    private readonly LinkedList<long> _cacheOrder = new();
    // Sin contexto de sincronización (pruebas) la carga continúa en otro hilo: la caché se protege.
    private readonly object _cacheSync = new();

    private Photo? _currentPhoto;
    private bool _disposed;
    private bool _syncingShowFaces;

    /// <summary>Crea el visor sobre una lista de fotos, empezando por <paramref name="startIndex"/>.</summary>
    public ViewerViewModel(AppServices services, IReadOnlyList<long> photoIds, int startIndex)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _photoIds = photoIds ?? throw new ArgumentNullException(nameof(photoIds));

        index = _photoIds.Count == 0 ? 0 : Math.Clamp(startIndex, 0, _photoIds.Count - 1);
        showFaces = _services.ShowFaces.Read();
        _services.ShowFaces.Changed += OnSharedShowFacesChanged;
        _services.PhotosChanged += OnPhotosChanged;
        LoadCurrentPhoto();
    }

    /// <summary>Se dispara cuando la ventana debe cerrarse (Esc o el botón Volver).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Se dispara al dar la vuelta a la lista: <c>true</c> si pasa de la última foto a la primera,
    /// <c>false</c> si pasa de la primera a la última.
    /// </summary>
    public event EventHandler<bool>? WrappedAround;

    /// <summary>Posición en la lista de fotos.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FirstCommand))]
    [NotifyCanExecuteChangedFor(nameof(LastCommand))]
    private int index;

    /// <summary>Identificador de la foto actual.</summary>
    public long PhotoId => _photoIds.Count == 0 ? 0 : _photoIds[Index];

    /// <summary>Miniatura o imagen de la foto actual.</summary>
    [ObservableProperty]
    private BitmapSource? image;

    /// <summary>Título «ROL-Carrete001-005.jpg · 5 de 36».</summary>
    public string Title
    {
        get
        {
            Photo? photo = CurrentPhoto();
            if (photo is null)
                return string.Empty;
            return $"{photo.FileName} · {Index + 1} de {_photoIds.Count}";
        }
    }

    /// <summary>Subtítulo «carpeta · fecha · personas».</summary>
    public string Subtitle => BuildSubtitle();

    /// <summary>Nombre de fichero de la foto actual, para la ficha de información.</summary>
    public string FileName => CurrentPhoto()?.FileName ?? string.Empty;

    /// <summary>Nombres de las personas identificadas en la foto actual (confirmadas y sugeridas).</summary>
    public string PeopleText => string.Join(", ",
        Faces.Where(face => !string.IsNullOrEmpty(face.PersonName)).Select(face => face.PersonName));

    /// <summary>Estrellas de la foto actual (0..5).</summary>
    public int Rating => CurrentPhoto()?.Rating ?? 0;

    /// <summary>Escoger de la foto actual.</summary>
    public Pick Pick => CurrentPhoto() is { } photo ? photo.Pick : Argos.Core.Model.Pick.None;

    /// <summary>Color de la foto actual.</summary>
    public ColorLabel Color => CurrentPhoto()?.Color ?? ColorLabel.None;

    /// <summary>Caras superpuestas de la foto actual (las ignoradas no se muestran).</summary>
    public ObservableCollection<FaceBoxViewModel> Faces { get; } = new();

    /// <summary>Hay caras que dibujar.</summary>
    public bool HasFaces => Faces.Count > 0;

    /// <summary>Cara seleccionada, o null.</summary>
    [ObservableProperty]
    private FaceBoxViewModel? selectedFace;

    /// <summary>Mostrar u ocultar las caras (tecla F); se recuerda entre sesiones.</summary>
    [ObservableProperty]
    private bool showFaces;

    /// <summary>Barra de información abierta (tecla I).</summary>
    [ObservableProperty]
    private bool showInfo;

    /// <summary>Motivo por el que no se puede mostrar la imagen, o null.</summary>
    [ObservableProperty]
    private string? imageError;

    /// <summary>Siguiente foto (flecha derecha, rueda o Espacio); tras la última, la primera.</summary>
    [RelayCommand(CanExecute = nameof(CanStep))]
    private void Next() => Step(1);

    /// <summary>Foto anterior (flecha izquierda); antes de la primera, la última.</summary>
    [RelayCommand(CanExecute = nameof(CanStep))]
    private void Previous() => Step(-1);

    private void Step(int direction)
    {
        if (!CanStep())
            return;

        int target = Index + direction;
        Index = WrapPosition(target);
        if (Index != target)
            WrappedAround?.Invoke(this, direction > 0);
    }

    /// <summary>Primera foto (Inicio).</summary>
    [RelayCommand(CanExecute = nameof(CanFirst))]
    private void First() => Index = 0;

    /// <summary>Última foto (Fin).</summary>
    [RelayCommand(CanExecute = nameof(CanLast))]
    private void Last()
    {
        if (_photoIds.Count > 0)
            Index = _photoIds.Count - 1;
    }

    /// <summary>Cierra el visor y vuelve a la rejilla con la foto actual como foco (Esc).</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Pide un nombre con autocompletado y confirma la cara; deshacible.</summary>
    [RelayCommand(CanExecute = nameof(CanEditFace))]
    private void NameFace(FaceBoxViewModel? face)
    {
        if (face is null || !CanEditFaces())
            return;

        IReadOnlyList<string> suggestions = _services.TryWithDatabase(session =>
            session.Db.Catalog.GetPeople().Select(person => person.Name).ToList()) ?? new List<string>();
        string? name = _services.Dialogs.Prompt("Nombrar cara", "¿Quién es?", face.PersonName, suggestions);
        if (string.IsNullOrWhiteSpace(name))
            return;

        name = name.Trim();
        // Crear la persona y asignar la cara en un solo paso de deshacer.
        bool written = _services.TryWithDatabase(session =>
        {
            Catalog catalog = session.Db.Catalog;
            using (session.Db.Undo.BeginGroup($"Nombrar cara como {name}"))
            {
                long personId = catalog.FindPersonByName(name)?.Id ?? catalog.CreatePerson(name);
                catalog.AssignFaces(new[] { face.FaceId }, personId);
            }

            return true;
        });
        if (!written)
            return;

        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Confirma la sugerencia de una cara (Intro sobre cara sugerida).</summary>
    [RelayCommand(CanExecute = nameof(CanEditFace))]
    private void ConfirmSuggestion(FaceBoxViewModel? face)
    {
        if (face is null || !CanEditFaces())
            return;

        bool assigned = _services.TryWithDatabase(session =>
        {
            Face? row = session.Db.Catalog.GetFace(face.FaceId);
            if (row?.SuggestedPersonId is not long personId)
                return false;

            session.Db.Catalog.AssignFaces(new[] { face.FaceId }, personId);
            return true;
        });
        if (!assigned)
            return;

        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Suelta la cara: sin persona y sin confirmar. Deshacible.</summary>
    [RelayCommand(CanExecute = nameof(CanEditFace))]
    private void UnassignFace(FaceBoxViewModel? face)
    {
        if (face is null || !CanEditFaces())
            return;

        _services.TryWithDatabase(session => session.Db.Catalog.UnassignFaces(new[] { face.FaceId }));
        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Ignora la cara; deja de mostrarse. Deshacible.</summary>
    [RelayCommand(CanExecute = nameof(CanEditFace))]
    private void IgnoreFace(FaceBoxViewModel? face)
    {
        if (face is null || !CanEditFaces())
            return;

        _services.TryWithDatabase(session => session.Db.Catalog.IgnoreFaces(new[] { face.FaceId }));
        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Borra la cara (Supr con cara seleccionada). Deshacible.</summary>
    [RelayCommand(CanExecute = nameof(CanEditFace))]
    private void DeleteFace(FaceBoxViewModel? face)
    {
        if (face is null || !CanEditFaces())
            return;

        _services.TryWithDatabase(session => session.Db.Catalog.DeleteFaces(new[] { face.FaceId }));
        if (ReferenceEquals(SelectedFace, face))
            SelectedFace = null;
        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Muestra u oculta la barra de información (tecla I).</summary>
    [RelayCommand]
    private void ToggleInfo() => ShowInfo = !ShowInfo;

    /// <summary>Abre la foto en el editor externo configurado.</summary>
    [RelayCommand]
    private void OpenInEditor()
    {
        string? path = _services.TryWithDatabase(session =>
        {
            Photo? photo = session.Db.Catalog.GetPhoto(PhotoId);
            return photo is null ? null : RelPath.ToAbsolute(session.RootPath, photo.RelPath);
        });
        if (path is null)
            return;

        try
        {
            string editor = _services.Settings.ExternalEditorPath ?? string.Empty;
            Process.Start(editor.Length > 0
                ? new ProcessStartInfo(editor, $"\"{path}\"") { UseShellExecute = true }
                : new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No se pudo abrir la foto", ex.Message);
        }
    }

    /// <summary>Empieza o para la grabación de la entrevista.</summary>
    [RelayCommand]
    private Task Interview() => _services.Interview.ToggleAsync();

    /// <summary>Añade una cara dibujada a mano (Mayús + arrastrar); luego pide nombre.</summary>
    public void AddManualFace(NormRect rect)
    {
        if (!CanEditFaces())
            return;

        NormRect stored = FaceRotation.ForStorage(rect, CurrentRotation());
        long id = _services.TryWithDatabase(session => session.Db.Catalog.InsertFace(
            new NewFace(PhotoId, stored, null, FaceState.Unconfirmed, FaceSource.Manual, null)));
        ReloadFaces();

        FaceBoxViewModel? created = Faces.FirstOrDefault(face => face.FaceId == id);
        if (created is not null)
            NameFace(created);
        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Mueve una cara (arrastrar); el rectángulo llega en coordenadas de pantalla.</summary>
    public void MoveFace(long faceId, NormRect rect)
    {
        if (!CanEditFaces())
            return;

        NormRect stored = FaceRotation.ForStorage(rect, CurrentRotation());
        _services.TryWithDatabase(session => session.Db.Catalog.SetFaceRect(faceId, stored));
        ReloadFaces();
        _services.RaiseFacesChanged();
    }

    /// <summary>Selecciona la cara indicada si está entre las visibles; si no, ninguna.</summary>
    public void SelectFace(long faceId) =>
        SelectedFace = Faces.FirstOrDefault(face => face.FaceId == faceId);

    /// <summary>Carga la imagen a resolución completa (cuando el zoom supera el 100 %).</summary>
    public void RequestFullResolution()
    {
        if (_photoIds.Count == 0 || _services.Session is not { })
            return;

        _ = LoadAtResolutionAsync(PhotoId, FullResolution);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.ClearViewerPhoto();
        _services.ShowFaces.Changed -= OnSharedShowFacesChanged;
        _services.PhotosChanged -= OnPhotosChanged;
        lock (_cacheSync)
        {
            _imageCache.Clear();
            _cacheOrder.Clear();
        }
    }

    partial void OnIndexChanged(int value) => LoadCurrentPhoto();

    partial void OnShowFacesChanged(bool value)
    {
        // Si el cambio viene del aviso compartido no se vuelve a escribir ni a reemitir.
        if (_syncingShowFaces)
            return;
        _services.ShowFaces.Persist(value);
    }

    private void OnSharedShowFacesChanged(object? sender, bool value)
    {
        if (ShowFaces == value)
            return;

        _syncingShowFaces = true;
        try
        {
            ShowFaces = value;
        }
        finally
        {
            _syncingShowFaces = false;
        }
    }

    private void OnPhotosChanged(object? sender, IReadOnlyCollection<long> ids) =>
        MemorySupport.Post(() => ApplyPhotosChanged(ids));

    private void ApplyPhotosChanged(IReadOnlyCollection<long> ids)
    {
        // La rotación de usuario cambia la imagen y los rectángulos: hay que rehacerlos.
        foreach (long id in ids)
            InvalidateCache(id);

        if (!ids.Contains(PhotoId))
            return;

        _currentPhoto = LoadPhoto(PhotoId);
        OnPropertyChanged(nameof(Rating));
        OnPropertyChanged(nameof(Pick));
        OnPropertyChanged(nameof(Color));
        OnPropertyChanged(nameof(Subtitle));
        ReloadFaces();
        LoadImage();
    }

    private void InvalidateCache(long photoId)
    {
        lock (_cacheSync)
        {
            if (_imageCache.Remove(photoId))
                _cacheOrder.Remove(photoId);
        }
    }

    private void LoadCurrentPhoto()
    {
        _currentPhoto = LoadPhoto(PhotoId);
        if (PhotoId != 0)
            _services.SetViewerPhoto(PhotoId);
        OnPropertyChanged(nameof(PhotoId));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(Rating));
        OnPropertyChanged(nameof(Pick));
        OnPropertyChanged(nameof(Color));

        ImageError = null;
        ReloadFaces();
        LoadImage();
        PreloadNeighbors();
    }

    private void ReloadFaces()
    {
        Faces.Clear();
        SelectedFace = null;

        if (_photoIds.Count == 0)
        {
            OnPropertyChanged(nameof(HasFaces));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(PeopleText));
            return;
        }

        (Dictionary<long, string> Names, IReadOnlyList<Face> Rows)? data = _services.TryWithDatabase(session =>
        {
            Dictionary<long, string> names = session.Db.Catalog.GetPeople()
                .ToDictionary(person => person.Id, person => person.Name);
            return (names, session.Db.Catalog.GetFacesForPhoto(PhotoId));
        });
        if (data is null)
        {
            OnPropertyChanged(nameof(HasFaces));
            OnPropertyChanged(nameof(Subtitle));
            OnPropertyChanged(nameof(PeopleText));
            return;
        }

        Dictionary<long, string> names = data.Value.Names;
        int rotation = CurrentRotation();

        foreach (Face face in data.Value.Rows)
        {
            if (face.State == FaceState.Ignored)
                continue;

            string? personName = ResolveName(names, face.PersonId);
            string? suggestedName = ResolveName(names, face.SuggestedPersonId);
            Faces.Add(new FaceBoxViewModel(face, personName, suggestedName, rotation));
        }

        OnPropertyChanged(nameof(HasFaces));
        // El subtítulo lleva las personas de la foto: cambia al renombrar o recargar caras.
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(PeopleText));
    }

    private static string? ResolveName(IReadOnlyDictionary<long, string> names, long? personId) =>
        personId is long id && names.TryGetValue(id, out string? name) ? name : null;

    private void LoadImage()
    {
        if (_photoIds.Count == 0 || _services.Session is not { })
        {
            Image = null;
            return;
        }

        long id = PhotoId;
        if (TryGetCached(id) is { } cached)
        {
            Image = cached;
            return;
        }

        Image = TryGetPreview(id);
        _ = LoadFullAsync(id);
    }

    private void PreloadNeighbors()
    {
        if (!CanStep())
            return;

        int previous = WrapPosition(Index - 1);
        int next = WrapPosition(Index + 1);
        PreloadAt(next);
        // Con dos fotos, la anterior y la siguiente son la misma.
        if (previous != next)
            PreloadAt(previous);
    }

    private void PreloadAt(int position)
    {
        long id = _photoIds[position];
        if (TryGetCached(id) is not null)
            return;

        // Solo se cachean las imágenes decodificadas a resolución de pantalla; la miniatura
        // se muestra al instante pero no ocupa el hueco de la imagen buena.
        _ = LoadFullAsync(id);
    }

    private Task LoadFullAsync(long id) => LoadAtResolutionAsync(id, ScreenLongSide());

    private async Task LoadAtResolutionAsync(long id, int maxLongSide)
    {
        try
        {
            (string Path, int Rotation)? info = _services.TryWithDatabase(session =>
            {
                Photo? photo = session.Db.Catalog.GetPhoto(id);
                return photo is null || photo.Missing
                    ? ((string Path, int Rotation)?)null
                    : (RelPath.ToAbsolute(session.RootPath, photo.RelPath), photo.UserRotation);
            });
            if (info is null)
            {
                if (id == PhotoId)
                    ImageError = "No se pudo abrir esta imagen: el archivo no está.";
                return;
            }

            string path = info.Value.Path;
            if (!File.Exists(path))
            {
                if (id == PhotoId)
                    ImageError = "No se pudo abrir esta imagen: puede que se haya movido o que el disco no esté conectado.";
                return;
            }

            int rotation = info.Value.Rotation;
            BitmapSource bitmap = await Task.Run(() => ImageLoader.Load(path, maxLongSide, rotation)).ConfigureAwait(true);

            if (maxLongSide != FullResolution)
                Cache(id, bitmap);
            if (id == PhotoId)
            {
                Image = bitmap;
                ImageError = null;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo cargar la imagen {id}: {ex.Message}");
            if (id == PhotoId)
                ImageError = $"No se pudo abrir esta imagen: {ex.Message}";
        }
    }

    private BitmapSource? TryGetPreview(long photoId)
    {
        try
        {
            return _services.Thumbs.TryGetCached(photoId);
        }
        catch (InvalidOperationException)
        {
            // Sin colección abierta no hay cargador de miniaturas.
            return null;
        }
    }

    private BitmapSource? TryGetCached(long photoId)
    {
        lock (_cacheSync)
        {
            if (!_imageCache.TryGetValue(photoId, out BitmapSource? bitmap))
                return null;

            _cacheOrder.Remove(photoId);
            _cacheOrder.AddFirst(photoId);
            return bitmap;
        }
    }

    private void Cache(long photoId, BitmapSource bitmap)
    {
        lock (_cacheSync)
        {
            if (_imageCache.ContainsKey(photoId))
            {
                _cacheOrder.Remove(photoId);
                _cacheOrder.AddFirst(photoId);
                return;
            }

            _imageCache[photoId] = bitmap;
            _cacheOrder.AddFirst(photoId);
            while (_imageCache.Count > ImageCacheCapacity)
            {
                long oldest = _cacheOrder.Last!.Value;
                _cacheOrder.RemoveLast();
                _imageCache.Remove(oldest);
            }
        }
    }

    private string BuildSubtitle()
    {
        Photo? photo = CurrentPhoto();
        if (photo is null || _services.Session is null)
            return string.Empty;

        var parts = new List<string>();
        string folder = RelPath.Parent(photo.RelPath);
        parts.Add(string.IsNullOrEmpty(folder) ? "Toda la colección" : LastSegment(folder));

        (string Date, IReadOnlyList<string> Names)? info = _services.TryWithDatabase(session =>
            (MemorySupport.DateText(session, photo), MemorySupport.PeopleNames(session, photo.Id)));
        if (info is not null)
        {
            parts.Add(info.Value.Date);
            if (info.Value.Names.Count > 0)
                parts.Add(string.Join(", ", info.Value.Names));
        }

        return string.Join(" · ", parts);
    }

    private static string LastSegment(string path)
    {
        string trimmed = path.TrimEnd('/');
        int slash = trimmed.LastIndexOf('/');
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    private int CurrentRotation() => _currentPhoto?.UserRotation ?? 0;

    private Photo? CurrentPhoto() => _currentPhoto;

    private Photo? LoadPhoto(long photoId) =>
        _photoIds.Count == 0
            ? null
            : _services.TryWithDatabase(session => session.Db.Catalog.GetPhoto(photoId));

    private bool CanStep() => _photoIds.Count > 1;

    /// <summary>Posición dentro de la lista, que se recorre en círculo.</summary>
    private int WrapPosition(int position) => (position + _photoIds.Count) % _photoIds.Count;

    private bool CanFirst() => Index > 0;

    private bool CanLast() => Index < _photoIds.Count - 1;

    private bool CanEditFace(FaceBoxViewModel? face) => face is not null && CanEditFaces();

    private bool CanEditFaces() =>
        _photoIds.Count > 0
        && _services.Session is { ReadOnly: false }
        && _services.Settings.OrganizeMode;

    private static int ScreenLongSide()
    {
        try
        {
            double scale = 1;
            if (Application.Current?.MainWindow is { } window)
                scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            double longSide = Math.Max(SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight) * scale;
            return (int)Math.Ceiling(longSide);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo medir la pantalla; uso {FallbackScreenLongSide} px: {ex.Message}");
            return FallbackScreenLongSide;
        }
    }
}
