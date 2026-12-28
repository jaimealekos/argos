using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.Core.Model;
using Argos.Core.Queries;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Memory;

/// <summary>Una foto dentro de un grupo de duplicados.</summary>
public sealed record DuplicatePhoto(long PhotoId, string RelPath, string SizeText, string DimensionsText, int Rating,
    int FaceCount);

/// <summary>Grupo de fotos casi iguales que se comparan en el diálogo de duplicados.</summary>
public sealed partial class DuplicateGroupItem : ObservableObject
{
    /// <summary>Crea el grupo a partir de sus fotos.</summary>
    public DuplicateGroupItem(IReadOnlyList<DuplicatePhoto> photos) =>
        Photos = photos ?? throw new ArgumentNullException(nameof(photos));

    /// <summary>Fotos del grupo: miniatura, ruta, dimensiones, tamaño, estrellas y caras.</summary>
    public IReadOnlyList<DuplicatePhoto> Photos { get; }
}

/// <summary>
/// Diálogo de duplicados: agrupa las fotos parecidas por su huella perceptual. Argos nunca
/// borra originales; solo ayuda a localizarlos para decidir a mano.
/// </summary>
public partial class DuplicatesViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly ObservableCollection<DuplicateGroupItem> _groups = new();
    private int _loadVersion;

    /// <summary>Crea el ViewModel y busca los duplicados en segundo plano.</summary>
    public DuplicatesViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Groups = _groups;
        StartLoad();
    }

    /// <summary>Grupos de duplicados encontrados.</summary>
    public IReadOnlyList<DuplicateGroupItem> Groups { get; }

    /// <summary>Cargador de miniaturas de la sesión, para las tarjetas del diálogo.</summary>
    public ThumbnailLoader? Thumbs
    {
        get
        {
            try
            {
                return _services.Session is null ? null : _services.Thumbs;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    /// <summary>Distancia máxima entre huellas, de 2 («Idénticas») a 12 («Parecidas»).</summary>
    [ObservableProperty]
    private int sensitivity = 6;

    /// <summary>Hay una búsqueda de duplicados en curso.</summary>
    [ObservableProperty]
    private bool isLoading;

    /// <summary>Se dispara al pedir mostrar una foto en su carpeta de la rejilla.</summary>
    public event EventHandler<DuplicatePhoto>? ShowInFolderRequested;

    /// <summary>Tarea de búsqueda en curso; las pruebas la esperan.</summary>
    internal Task LoadTask { get; private set; } = Task.CompletedTask;

    /// <summary>Pide navegar a la carpeta de la foto en la rejilla.</summary>
    [RelayCommand]
    private void ShowInFolder(DuplicatePhoto photo) => ShowInFolderRequested?.Invoke(this, photo);

    /// <summary>Abre el Explorador con la foto seleccionada.</summary>
    [RelayCommand]
    private void ShowInExplorer(DuplicatePhoto photo)
    {
        if (_services.Session is not { } session)
            return;

        try
        {
            string absolute = Path.Combine(session.RootPath, photo.RelPath.Replace('/', Path.DirectorySeparatorChar));
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{absolute}\"") { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No se ha podido abrir el Explorador", ex.Message);
        }
    }

    partial void OnSensitivityChanged(int value)
    {
        if (value < 2)
        {
            Sensitivity = 2;
            return;
        }
        if (value > 12)
        {
            Sensitivity = 12;
            return;
        }

        StartLoad();
    }

    /// <summary>
    /// Lanza una búsqueda nueva. Cada carga lleva un número de versión: si mientras busca se
    /// pide otra, la primera descarta su resultado al llegar y solo pinta la última.
    /// </summary>
    private void StartLoad()
    {
        Interlocked.Increment(ref _loadVersion);
        IsLoading = true;
        LoadTask = Task.Run(Load);
    }

    private void Load()
    {
        int version = Volatile.Read(ref _loadVersion);
        try
        {
            if (_services.Session is not { } session)
            {
                MemorySupport.Post(() => IsLoading = false);
                return;
            }

            var items = new List<DuplicateGroupItem>();
            lock (BrowserDatabase.Lock)
            {
                IReadOnlyList<DuplicateGroup> found = Duplicates.Find(session.Db, Sensitivity);
                foreach (DuplicateGroup group in found)
                {
                    var photos = new List<DuplicatePhoto>(group.PhotoIds.Count);
                    foreach (long id in group.PhotoIds)
                    {
                        if (session.Db.Catalog.GetPhoto(id) is not { } photo)
                            continue;

                        int faces = session.Db.Catalog.GetFacesForPhoto(id).Count;
                        photos.Add(new DuplicatePhoto(photo.Id, photo.RelPath, MemorySupport.FormatSize(photo.Size),
                            MemorySupport.FormatDimensions(photo.Width, photo.Height), photo.Rating, faces));
                    }

                    if (photos.Count > 1)
                        items.Add(new DuplicateGroupItem(photos));
                }
            }

            MemorySupport.Post(() =>
            {
                if (version != Volatile.Read(ref _loadVersion))
                    return;

                _groups.Clear();
                foreach (DuplicateGroupItem item in items)
                    _groups.Add(item);
                IsLoading = false;
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            MemorySupport.Post(() =>
            {
                if (version != Volatile.Read(ref _loadVersion))
                    return;

                IsLoading = false;
                _services.Dialogs.ShowError("No se han podido buscar los duplicados", ex.Message);
            });
        }
    }
}
