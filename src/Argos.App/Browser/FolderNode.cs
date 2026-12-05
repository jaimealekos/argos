using System.Collections.ObjectModel;
using System.Globalization;
using Argos.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Browser;

/// <summary>
/// Nodo del árbol de carpetas: nombre legible, fecha del nombre y número de fotos
/// (incluidas las de sus subcarpetas).
/// </summary>
public partial class FolderNode : ObservableObject
{
    private static readonly string[] ShortMonths =
        { "ene", "feb", "mar", "abr", "may", "jun", "jul", "ago", "sep", "oct", "nov", "dic" };

    private static readonly CultureInfo Spanish = new("es-ES");

    private int _photoCount;

    /// <summary>Crea un nodo de carpeta.</summary>
    public FolderNode(long folderId, string relPath, string name, int photoCount, bool hasNote = false)
    {
        FolderId = folderId;
        RelPath = relPath;
        Name = name;
        PhotoCount = photoCount;
        HasNote = hasNote;
        Date = FolderDate.TryParse(name);
        (DateText, DisplayName) = SplitDate(name, Date);
    }

    /// <summary>Identificador de la carpeta en la base; 0 para la raíz sintética.</summary>
    public long FolderId { get; }

    /// <summary>Ruta relativa a la raíz de la colección; vacía para «Toda la colección».</summary>
    public string RelPath { get; }

    /// <summary>Nombre de la carpeta tal cual figura en disco.</summary>
    public string Name { get; }

    /// <summary>Fecha de carpeta legible («11 ago 1989», «feb 1992», «1992») o null.</summary>
    public string? DateText { get; }

    /// <summary>Nombre sin el prefijo de fecha si lo llevaba.</summary>
    public string DisplayName { get; }

    /// <summary>Número de fotos, sumando las de sus subcarpetas.</summary>
    public int PhotoCount
    {
        get => _photoCount;
        internal set
        {
            if (_photoCount == value)
                return;
            _photoCount = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CountText));
            OnPropertyChanged(nameof(CountNumber));
            OnPropertyChanged(nameof(RowToolTip));
            OnPropertyChanged(nameof(AccessibleName));
        }
    }

    /// <summary>La carpeta tiene nota; el árbol muestra el glifo correspondiente.</summary>
    public bool HasNote { get; }

    /// <summary>Color del estado del carrete de esta carpeta de primer nivel, o null (propuesta 29).</summary>
    [ObservableProperty]
    private string? rollStatusColor;

    /// <summary>Globo del punto del carrete («Archivado · Fomapan 100»), o null.</summary>
    [ObservableProperty]
    private string? rollTooltip;

    /// <summary>Subcarpetas ordenadas (por fecha si todas la tienen; si no, natural).</summary>
    public ObservableCollection<FolderNode> Children { get; } = new();

    /// <summary>Fecha extraída del nombre, para ordenar y formatear.</summary>
    internal FolderDate? Date { get; }

    /// <summary>Es la fila «Toda la colección» (folderId 0).</summary>
    public bool IsRoot => FolderId == 0;

    /// <summary>Profundidad en el árbol: 0 para «Toda la colección» (docs/DISENO.md §14.2.1).</summary>
    public int Level { get; internal set; }

    /// <summary>Indica si el nodo está desplegado en el árbol.</summary>
    [ObservableProperty]
    private bool isExpanded;

    /// <summary>La fila está seleccionada en el árbol; lo marca el ViewModel (docs/DISENO.md §14.2.5).</summary>
    [ObservableProperty]
    private bool isSelected;

    /// <summary>Foto(s) contadas con la palabra: «36 fotos» / «1 foto»; la usan el globo y el lector.</summary>
    public string CountText => PhotoCount == 1 ? "1 foto" : $"{PhotoCount.ToString("N0", Spanish)} fotos";

    /// <summary>Contador de la fila en solo cifras («36», «1.204»), sin la palabra «fotos» (§14.2.1).</summary>
    public string CountNumber => PhotoCount.ToString("N0", Spanish);

    /// <summary>Globo de la fila: «1989.08.11 Playa de Gandía · 36 fotos».</summary>
    public string RowToolTip => $"{Name} · {CountText}";

    /// <summary>Nombre para el lector de pantalla: «1989.08.11 Playa de Gandía, 36 fotos».</summary>
    public string AccessibleName => HasNote ? $"{Name}, {CountText}, con nota" : $"{Name}, {CountText}";

    private static (string? DateText, string DisplayName) SplitDate(string name, FolderDate? date)
    {
        if (date is not { } value)
            return (null, name);

        string rest = name.Length > 10 ? name.Substring(10).TrimStart(' ', '.', '-', '_') : string.Empty;
        string display = rest.Length > 0 ? rest : name;
        return (Format(value), display);
    }

    private static string Format(FolderDate date) => date.Precision switch
    {
        DatePrecision.Day => $"{date.Day} {ShortMonths[date.Month - 1]} {date.Year}",
        DatePrecision.Month => $"{ShortMonths[date.Month - 1]} {date.Year}",
        DatePrecision.Year => date.Year.ToString(CultureInfo.InvariantCulture),
        _ => string.Empty,
    };
}
