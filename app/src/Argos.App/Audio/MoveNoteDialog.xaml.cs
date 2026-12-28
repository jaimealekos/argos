using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Audio;

/// <summary>Una foto del selector de «Mover a otra foto».</summary>
public sealed record MovePhotoItem(long PhotoId, string FileName, string FolderName, bool SameFolder);

/// <summary>Fotos disponibles para mover una nota, con búsqueda por nombre.</summary>
public partial class MoveNoteViewModel : ObservableObject
{
    private readonly List<MovePhotoItem> _all = new();

    /// <summary>Carga todas las fotos, con las de la misma carpeta primero.</summary>
    public MoveNoteViewModel(AppServices services, long currentPhotoId)
    {
        ArgumentNullException.ThrowIfNull(services);

        IReadOnlyList<Photo> photos = services.TryWithDatabase(session => session.Db.Catalog.GetPhotos())
            ?? Array.Empty<Photo>();
        Photo? current = photos.FirstOrDefault(photo => photo.Id == currentPhotoId);
        string currentFolder = current is null ? string.Empty : FolderOf(current.RelPath);

        foreach (Photo photo in photos.Where(photo => photo.Id != currentPhotoId))
        {
            string folder = FolderOf(photo.RelPath);
            _all.Add(new MovePhotoItem(photo.Id, photo.FileName, FolderName(folder),
                string.Equals(folder, currentFolder, StringComparison.OrdinalIgnoreCase)));
        }

        _all.Sort((left, right) =>
        {
            int byFolder = right.SameFolder.CompareTo(left.SameFolder);
            return byFolder != 0
                ? byFolder
                : string.Compare(left.FileName, right.FileName, StringComparison.OrdinalIgnoreCase);
        });

        try
        {
            Thumbs = services.Thumbs;
        }
        catch (InvalidOperationException ex)
        {
            Trace.TraceWarning($"No puedo cargar las miniaturas del selector de foto: {ex.Message}");
            Thumbs = null;
        }

        Rebuild();
    }

    /// <summary>Cargador de miniaturas de la colección, o null.</summary>
    public ThumbnailLoader? Thumbs { get; }

    /// <summary>Fotos que cumplen la búsqueda.</summary>
    public ObservableCollection<MovePhotoItem> Items { get; } = new();

    /// <summary>Texto de búsqueda por nombre de foto o de carpeta.</summary>
    [ObservableProperty]
    private string searchText = string.Empty;

    /// <summary>Foto elegida.</summary>
    [ObservableProperty]
    private MovePhotoItem? selectedItem;

    partial void OnSearchTextChanged(string value) => Rebuild();

    private void Rebuild()
    {
        string text = SearchText?.Trim() ?? string.Empty;
        Items.Clear();
        foreach (MovePhotoItem item in _all)
        {
            if (text.Length == 0
                || item.FileName.Contains(text, StringComparison.OrdinalIgnoreCase)
                || item.FolderName.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                Items.Add(item);
            }
        }
    }

    private static string FolderOf(string relPath)
    {
        int slash = relPath.LastIndexOf('/');
        return slash < 0 ? string.Empty : relPath[..slash];
    }

    private static string FolderName(string folder) =>
        string.IsNullOrEmpty(folder) ? "Raíz de la colección" : Path.GetFileName(folder);
}

/// <summary>Selector modal para mover una nota a otra foto.</summary>
public partial class MoveNoteDialog : Window
{
    /// <summary>Crea el selector sobre una foto concreta.</summary>
    public MoveNoteDialog(AppServices services, long currentPhotoId)
    {
        ArgumentNullException.ThrowIfNull(services);
        InitializeComponent();
        DataContext = new MoveNoteViewModel(services, currentPhotoId);
    }

    /// <summary>Foto elegida, o null si se cancela.</summary>
    public long? SelectedPhotoId { get; private set; }

    private MoveNoteViewModel ViewModel => (MoveNoteViewModel)DataContext;

    private void OnMoveClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedItem is not { } item)
            return;
        SelectedPhotoId = item.PhotoId;
        DialogResult = true;
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => DialogResult = false;
}
