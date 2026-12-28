using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Model;
using Argos.Core.Settings;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Home;

/// <summary>
/// Pantalla de Inicio: tarjetas de las colecciones conocidas, alta, apertura, renombrado y baja
/// de la lista (nunca borra ficheros).
/// </summary>
public partial class HomeViewModel : ObservableObject
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Portadas que se toman para el mosaico de una tarjeta.</summary>
    private const int CoverCount = 4;

    private readonly AppServices _services;
    private readonly RangeObservableCollection<CollectionCard> _cards = new();
    private IReadOnlyList<CollectionEntry> _shownCollections = Array.Empty<CollectionEntry>();

    /// <summary>Crea el ViewModel de Inicio.</summary>
    public HomeViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _services.SettingsChanged += OnSettingsChanged;
        Reload();
    }

    /// <summary>
    /// Despachador de la interfaz; null cuando no hay aplicación WPF (pruebas), en cuyo caso las
    /// mutaciones de <see cref="Cards"/> se hacen en el hilo que llama. Inyectable en pruebas.
    /// </summary>
    internal Dispatcher? Dispatcher { get; set; } = Application.Current?.Dispatcher;

    /// <summary>Tarjetas de colección en el orden fijo elegido por el usuario.</summary>
    public ObservableCollection<CollectionCard> Cards => _cards;

    /// <summary>Modo ordenar: las tarjetas se arrastran para cambiar su posición.</summary>
    [ObservableProperty]
    private bool _isOrdering;

    /// <summary>Abre la colección de la tarjeta.</summary>
    [RelayCommand]
    private async Task OpenAsync(CollectionCard? card)
    {
        if (card is null)
            return;

        if (!Directory.Exists(card.Path))
        {
            _services.Dialogs.ShowError("No se pudo abrir la colección",
                $"{card.Path} no está disponible. Comprueba que el disco o la unidad de red están conectados.");
            return;
        }

        IsOrdering = false;
        await _services.OpenCollectionAsync(card.Path);
    }

    /// <summary>Elige una carpeta, la añade a la lista y la abre.</summary>
    [RelayCommand]
    private async Task AddAsync()
    {
        string? path = _services.Dialogs.PickFolder("Elige una carpeta con fotos");
        if (string.IsNullOrWhiteSpace(path))
            return;

        if (!Directory.Exists(path))
        {
            _services.Dialogs.ShowError("No se pudo abrir la colección",
                $"{path} no está disponible. Comprueba que el disco o la unidad de red están conectados.");
            return;
        }

        string normalized = Path.GetFullPath(path);
        bool? negatives = _services.Dialogs.AskNegativesCollection(Path.GetFileName(normalized));
        if (negatives is null)
            return;

        // La marca viaja en collection.json, también si la colección se abrirá en solo lectura.
        if (!CollectionIdentity.TryWriteNegatives(normalized, negatives.Value))
        {
            _services.Dialogs.ShowError("No se pudieron guardar los datos de la colección",
                $"No se pudo escribir {CollectionIdentity.FilePath(normalized)}. " +
                "Comprueba que la carpeta admite escritura y vuelve a intentarlo.");
            return;
        }

        IsOrdering = false;
        // El nombre guardado con la colección manda; el fichero se escribe al abrirla, cuando ya se
        // sabe si la sesión es de solo lectura.
        _services.AdoptCollection(normalized, writeToCollection: false);

        await _services.OpenCollectionAsync(normalized);
    }

    /// <summary>Marca o desmarca la colección como de negativos desde «Más acciones».</summary>
    [RelayCommand]
    private void ToggleNegatives(CollectionCard? card)
    {
        if (card is null)
            return;

        bool negatives = !CollectionIdentity.ReadNegatives(card.Path);
        if (!CollectionIdentity.TryWriteNegatives(card.Path, negatives))
        {
            _services.Dialogs.ShowError("No se pudo cambiar la colección de negativos",
                $"No se pudo escribir {CollectionIdentity.FilePath(card.Path)}. " +
                "Comprueba que la carpeta admite escritura y vuelve a intentarlo.");
            return;
        }

        // Avisa a la barra superior para que la pestaña Negativos aparezca o desaparezca ya.
        _services.UpdateSettings(s => s);
    }

    /// <summary>Quita la colección de la lista, sin tocar las fotos ni los datos.</summary>
    [RelayCommand]
    private void Remove(CollectionCard? card)
    {
        if (card is null)
            return;

        bool confirmed = _services.Dialogs.Confirm($"¿Quitar «{card.Name}» de la lista?",
            "Las fotos y los datos de Argos no se borran. Puedes volver a añadirla cuando quieras.",
            "Quitar", danger: true);
        if (!confirmed)
            return;

        _services.UpdateSettings(s => _services.SettingsStore.RemoveCollection(s, card.Path));
    }

    /// <summary>Mueve la tarjeta a otra posición del orden fijo y lo guarda en settings.json al momento.</summary>
    [RelayCommand]
    private void MoveCollection((CollectionCard? Card, int NewIndex) request)
    {
        if (request.Card is null)
            return;

        _services.UpdateSettings(s =>
            _services.SettingsStore.MoveCollection(s, request.Card.Path, request.NewIndex));
    }

    /// <summary>
    /// Elige una foto de la colección, la encuadra y la guarda como portada propia sin tocar el original.
    /// Si la foto es la misma que la portada actual, el diálogo arranca con su encuadre guardado.
    /// </summary>
    [RelayCommand]
    private void ChangeCover(CollectionCard? card)
    {
        if (card is null || !card.Available || card.ReadOnly)
            return;

        if (!Directory.Exists(card.Path))
        {
            _services.Dialogs.ShowError("No se pudo cambiar la portada",
                $"{card.Path} no está disponible. Comprueba que el disco o la unidad de red están conectados.");
            return;
        }

        SavedCover? saved = CollectionCover.Read(card.Path);
        string initialDirectory = card.Path;
        string? savedPhoto = null;
        if (saved is not null)
        {
            savedPhoto = CollectionCover.ResolvePhotoPath(card.Path, saved);
            if (savedPhoto is not null && File.Exists(savedPhoto))
                initialDirectory = Path.GetDirectoryName(savedPhoto) ?? card.Path;
        }

        string? photo = _services.Dialogs.PickOpenFile(
            "Elige la foto de portada", HomeCover.ImageFilter, initialDirectory);
        if (string.IsNullOrWhiteSpace(photo))
            return;

        if (!CollectionCover.IsInside(card.Path, photo))
        {
            _services.Dialogs.ShowError("La foto no está en la colección",
                $"{photo} está fuera de {card.Path} o dentro de su carpeta de datos. " +
                "Elige una foto de la colección.");
            return;
        }

        CoverCrop? initial = saved is not null && savedPhoto is not null &&
                             CollectionCover.SamePhoto(card.Path, saved.PhotoPath, photo)
            ? saved.Crop
            : null;

        (double frameWidth, double frameHeight) = HomeCover.FrameSize();
        CoverCrop? crop;
        try
        {
            crop = _services.Dialogs.CropCover(photo, frameWidth / frameHeight, initial);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedImageException)
        {
            _services.Dialogs.ShowError("No se pudo leer esa foto", ex.Message);
            return;
        }

        if (crop is null)
            return;

        byte[] jpeg;
        try
        {
            jpeg = CollectionCover.Save(card.Path, photo, crop.Value,
                (int)Math.Round(frameWidth * HomeCover.OutputScale),
                (int)Math.Round(frameHeight * HomeCover.OutputScale));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   ArgumentException or NotSupportedImageException)
        {
            _services.Dialogs.ShowError("No se pudo guardar la foto de portada", ex.Message);
            return;
        }

        ApplyCover(card.Path, jpeg);
    }

    /// <summary>Quita la portada propia y vuelve al mosaico de siempre.</summary>
    [RelayCommand]
    private void RemoveCover(CollectionCard? card)
    {
        if (card is null || card.ReadOnly)
            return;
        if (!card.HasCustomCover && !CollectionCover.HasCover(card.Path))
            return;

        try
        {
            CollectionCover.Remove(card.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _services.Dialogs.ShowError("No se pudo quitar la foto de portada", ex.Message);
            return;
        }

        ApplyCover(card.Path, null);
    }

    /// <summary>Marca o desmarca la colección como solo lectura en este ordenador.</summary>
    [RelayCommand]
    private void ToggleReadOnly(CollectionCard? card)
    {
        if (card is null)
            return;

        CollectionEntry? entry = _services.SettingsStore.FindCollection(_services.Settings, card.Path);
        bool readOnly = !(entry?.ReadOnly ?? card.ReadOnly);
        // Si la colección se abrió por adelantado para escribir, se descarta: no debe reutilizarse
        // ni dejar copia ni miniaturas en una colección que pasa a leerse.
        _services.InvalidatePrefetch(card.Path);
        _services.UpdateSettings(s => _services.SettingsStore.SetCollectionReadOnly(s, card.Path, readOnly));
    }

    /// <summary>Cambia el nombre visible de la colección.</summary>
    [RelayCommand]
    private void Rename(CollectionCard? card)
    {
        if (card is null)
            return;

        string? name = _services.Dialogs.Prompt("Renombrar colección", "Nombre", card.Name);
        if (string.IsNullOrWhiteSpace(name))
            return;

        string trimmed = name.Trim();
        AppServices.CollectionNameSave save = _services.RenameCollection(card.Path, trimmed);
        if (!save.SavedInCollection)
        {
            // Con «Solo lectura» el nombre se guarda igualmente en este ordenador: es informativo,
            // no un error, y se reintentará escribir en la colección al abrirla con escritura.
            if (card.ReadOnly)
                _services.Dialogs.Toast(save.Warning!);
            else
                _services.Dialogs.ShowError("No se pudo guardar el nombre en la colección", save.Warning!);
        }
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        // Cambiar el tema o el tamaño de las miniaturas no obliga a rehacer las tarjetas.
        if (!CollectionsEqual(_shownCollections, _services.Settings.Collections))
            Reload();
    }

    private void Reload()
    {
        _shownCollections = _services.Settings.Collections;
        var built = new List<CollectionCard>(_shownCollections.Count);
        foreach (CollectionEntry entry in _shownCollections)
            built.Add(BuildCard(entry));
        Post(() => _cards.ReplaceAll(built));

        _ = LoadPreviewsAsync();
    }

    /// <summary>Vista previa con la que se pintó cada tarjeta, por ruta.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, HomePreview> _shownPreviews =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Versión de la vista previa de cada tarjeta; una carga antigua no debe pisar un cambio de portada.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> _previewVersions =
        new(StringComparer.OrdinalIgnoreCase);

    private CollectionCard BuildCard(CollectionEntry entry)
    {
        bool available = Directory.Exists(entry.Path);
        string? lastOpened = entry.LastOpenedUtc == default
            ? null
            : $"Abierta el {entry.LastOpenedUtc.ToLocalTime().ToString("d MMMM 'de' yyyy", Spanish)}";

        // La vista previa guardada en disco local nace con la tarjeta: sin esperar a la red.
        (int? photoCount, IReadOnlyList<BitmapSource> covers, BitmapSource? customCover) = available
            ? ReadCachedPreview(entry.Path)
            : (null, Array.Empty<BitmapSource>(), null);
        return new CollectionCard(entry.Path, entry.Name, photoCount, covers, available, lastOpened,
            customCover, entry.ReadOnly);
    }

    /// <summary>Vista previa guardada en disco local; vacía si no hay o alguna portada no se puede decodificar.</summary>
    private (int? PhotoCount, IReadOnlyList<BitmapSource> Covers, BitmapSource? CustomCover) ReadCachedPreview(
        string path)
    {
        HomePreview? cached = _services.LocalCache.ReadHomePreview(path);
        IReadOnlyList<BitmapSource>? covers = cached is null ? null : TryDecodeAll(cached.CoverJpegs, path);
        if (covers is null)
        {
            _shownPreviews.TryRemove(path, out _);
            return (null, Array.Empty<BitmapSource>(), null);
        }

        BitmapSource? custom = cached?.CustomCoverJpeg is { } jpeg ? TryDecode(jpeg, path) : null;
        _shownPreviews[path] = cached!;
        return (cached!.PhotoCount, covers, custom);
    }

    /// <summary>Lee las portadas y el número de fotos fuera del hilo de interfaz.</summary>
    private async Task LoadPreviewsAsync()
    {
        CollectionEntry[] entries = _shownCollections.ToArray();
        foreach (CollectionEntry entry in entries)
        {
            int index = OnDispatcher(() => IndexOf(entry.Path));
            if (index < 0)
                continue;

            CollectionCard? card = OnDispatcher(() => index < _cards.Count ? _cards[index] : null);
            if (card is null || !card.Available)
                continue;

            int version = PreviewVersion(entry.Path);

            // Sin despachador (pruebas) no hay hilo de interfaz que proteger: se lee en el hilo
            // que llama para que la mutación no compita con quien recorre las tarjetas.
            HomePreview? fresh = Dispatcher is null
                ? ReadPreview(entry.Path)
                : await Task.Run(() => ReadPreview(entry.Path));
            if (fresh is null || version != PreviewVersion(entry.Path) || SameAsCached(card, fresh))
                continue;

            _services.LocalCache.WriteHomePreview(entry.Path, fresh);
            _shownPreviews[entry.Path] = fresh;
            CollectionCard readyCard = card;
            IReadOnlyList<BitmapSource>? covers = TryDecodeAll(fresh.CoverJpegs, entry.Path);
            if (covers is null)
                continue;

            BitmapSource? custom = fresh.CustomCoverJpeg is { } jpeg ? TryDecode(jpeg, entry.Path) : null;
            Post(() =>
            {
                if (version != PreviewVersion(entry.Path))
                    return;

                int current = IndexOf(entry.Path);
                if (current == index)
                {
                    _cards[index] = readyCard with
                    {
                        PhotoCount = fresh.PhotoCount,
                        Covers = covers,
                        CustomCover = custom,
                    };
                }
            });
        }
    }

    /// <summary>
    /// La tarjeta ya enseña lo mismo que se acaba de leer: no se toca, para que no parpadee. Se
    /// compara con los datos con que nació la tarjeta, guardados en memoria (sin leer disco).
    /// </summary>
    private bool SameAsCached(CollectionCard card, HomePreview fresh)
    {
        return _shownPreviews.TryGetValue(card.Path, out HomePreview? cached)
            && cached.PhotoCount == fresh.PhotoCount
            && cached.CoverJpegs.Count == fresh.CoverJpegs.Count
            && cached.CoverJpegs.Zip(fresh.CoverJpegs).All(pair => pair.First.AsSpan().SequenceEqual(pair.Second))
            && SameBytes(cached.CustomCoverJpeg, fresh.CustomCoverJpeg);
    }

    private static bool SameBytes(byte[]? left, byte[]? right) =>
        left is null ? right is null : right is not null && left.AsSpan().SequenceEqual(right);

    /// <summary>Ejecuta una acción en el despachador; si ya es el suyo, la ejecuta directamente.</summary>
    private void Post(Action action)
    {
        Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.Invoke(action);
    }

    /// <summary>Evalúa una función en el despachador y devuelve su resultado.</summary>
    private T OnDispatcher<T>(Func<T> function)
    {
        Dispatcher? dispatcher = Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            return function();

        return dispatcher.Invoke(function);
    }

    private int IndexOf(string path)
    {
        string normalized = Path.GetFullPath(path);
        for (int i = 0; i < _cards.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(_cards[i].Path), normalized, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    private static bool CollectionsEqual(IReadOnlyList<CollectionEntry> left, IReadOnlyList<CollectionEntry> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;

        for (int i = 0; i < left.Count; i++)
        {
            if (!string.Equals(left[i].Path, right[i].Path, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left[i].Name, right[i].Name, StringComparison.Ordinal) ||
                left[i].LastOpenedUtc != right[i].LastOpenedUtc ||
                left[i].ReadOnly != right[i].ReadOnly)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Lee número de fotos y 4 portadas (JPEG) sin abrir la colección para escribir; null si no hay
    /// base que leer o falla la lectura.
    /// </summary>
    private static HomePreview? ReadPreview(string rootPath)
    {
        string argosDir = Path.Combine(rootPath, "_argos");
        byte[]? customCover = ReadCustomCover(rootPath);
        if (!File.Exists(Path.Combine(argosDir, "argos.db")))
        {
            return customCover is null
                ? null
                : new HomePreview(null, Array.Empty<byte[]>(), customCover);
        }

        try
        {
            using CatalogDb db = CatalogDb.Open(argosDir, JournalMode.Delete, readOnly: true);
            int count = db.Catalog.CountPhotos();

            var covers = new List<byte[]>(CoverCount);
            if (File.Exists(Path.Combine(argosDir, "thumbs.db")))
            {
                using BlobCache thumbs = BlobCache.OpenThumbs(argosDir, JournalMode.Delete, readOnly: true);
                IEnumerable<Folder> topLevel = db.Catalog.GetFolders()
                    .Where(folder => folder.ParentId is null)
                    .OrderBy(folder => folder.Name, NaturalComparer.Instance)
                    .Take(CoverCount);

                foreach (Folder folder in topLevel)
                {
                    long? coverId = db.Catalog.GetEffectiveCover(folder.Id);
                    if (coverId is not long id)
                        continue;

                    byte[]? jpeg = thumbs.Get(id);
                    if (jpeg is not null)
                        covers.Add(jpeg);
                }
            }

            return new HomePreview(count, covers, customCover);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"No puedo leer la vista previa de '{rootPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>Lee la portada propia de la colección, si existe; un fallo de lectura la ignora.</summary>
    private static byte[]? ReadCustomCover(string rootPath)
    {
        string path = CollectionCover.CoverPath(rootPath);
        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"No puedo leer la portada de '{rootPath}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Refresca la tarjeta al momento tras guardar o quitar la portada: descarta la caché local, cambia
    /// el recorte en memoria y deja que la lectura de fondo vuelva a guardar la vista previa.
    /// </summary>
    private void ApplyCover(string path, byte[]? customCoverJpeg)
    {
        BumpPreviewVersion(path);
        BitmapSource? custom = customCoverJpeg is null ? null : TryDecode(customCoverJpeg, path);
        HomePreview? previous = _shownPreviews.TryGetValue(path, out HomePreview? cached) ? cached : null;
        if (previous is not null)
        {
            var updated = new HomePreview(previous.PhotoCount, previous.CoverJpegs, customCoverJpeg);
            _services.LocalCache.WriteHomePreview(path, updated);
            _shownPreviews[path] = updated;
        }
        else
        {
            // Sin vista previa en memoria hay que volver a componerla desde la colección.
            _services.LocalCache.Invalidate(path);
            _shownPreviews.TryRemove(path, out _);
        }

        Post(() =>
        {
            int current = IndexOf(path);
            if (current >= 0)
                _cards[current] = _cards[current] with { CustomCover = custom };
        });

        if (previous is null)
            _ = LoadPreviewsAsync();
    }

    private int PreviewVersion(string path) =>
        _previewVersions.TryGetValue(path, out int version) ? version : 0;

    private void BumpPreviewVersion(string path) =>
        _previewVersions.AddOrUpdate(path, 1, (_, version) => version + 1);

    /// <summary>Decodifica una portada concreta; null (y traza) si no se puede leer.</summary>
    private static BitmapSource? TryDecode(byte[] jpeg, string path)
    {
        try
        {
            return Decode(jpeg);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or IOException or FormatException)
        {
            System.Diagnostics.Trace.TraceWarning($"Una portada de '{path}' no se puede decodificar: {ex.Message}");
            return null;
        }
    }

    /// <summary>Decodifica las portadas; null (y traza) si alguna no se puede leer.</summary>
    private static IReadOnlyList<BitmapSource>? TryDecodeAll(IReadOnlyList<byte[]> jpegs, string path)
    {
        try
        {
            return jpegs.Select(Decode).ToList();
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or IOException or FormatException)
        {
            System.Diagnostics.Trace.TraceWarning($"Las portadas de '{path}' no se pueden decodificar: {ex.Message}");
            return null;
        }
    }

    private static BitmapSource Decode(byte[] jpeg)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(jpeg, writable: false);
        image.EndInit();
        image.Freeze();
        return image;
    }

    /// <summary>Colección que notifica un solo cambio al sustituir todos sus elementos.</summary>
    private sealed class RangeObservableCollection<T> : ObservableCollection<T>
    {
        public void ReplaceAll(IEnumerable<T> items)
        {
            Items.Clear();
            foreach (T item in items)
                Items.Add(item);
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }
}
