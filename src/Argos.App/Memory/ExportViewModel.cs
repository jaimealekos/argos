using System.Diagnostics;
using System.IO;
using Argos.App.Shell;
using Argos.Core.Export;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Memory;

/// <summary>Qué se quiere exportar.</summary>
public enum ExportKind
{
    /// <summary>Carpeta de JPG reducidos.</summary>
    Jpeg,

    /// <summary>Hoja de contactos en PDF.</summary>
    ContactSheet,

    /// <summary>Álbum en PDF, una foto por página.</summary>
    Album,

    /// <summary>XMP estándar en `_argos\xmp`.</summary>
    Xmp,
}

/// <summary>
/// Diálogo de exportación: elige el formato, el destino y las opciones, y exporta en
/// segundo plano con progreso y cancelación.
/// </summary>
public partial class ExportViewModel : ObservableObject
{
    private const int JpegQuality = 90;
    private const int BytesPerPixel = 3;
    private const int JpegEstimateCompression = 10;

    private readonly AppServices _services;
    private readonly IReadOnlyList<long> _photoIds;
    private CancellationTokenSource? _cts;
    private long _sourceBytes;

    /// <summary>Crea el ViewModel de exportación para una selección de fotos.</summary>
    public ExportViewModel(AppServices services, IReadOnlyList<long> photoIds, string defaultTitle)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _photoIds = photoIds ?? throw new ArgumentNullException(nameof(photoIds));
        title = defaultTitle ?? string.Empty;
        kind = ExportKind.Jpeg;
        names = NamePattern.FolderAndName;
        target = ProposedTarget(title);
        // El XMP se escribe dentro de `_argos\xmp`: en solo lectura no se ofrece.
        Kinds = services.Session is { ReadOnly: true }
            ? new[] { ExportKind.Jpeg, ExportKind.ContactSheet, ExportKind.Album }
            : Enum.GetValues<ExportKind>();

        MeasureSourceBytes();
    }

    /// <summary>Formatos que ofrece el diálogo; sin XMP cuando la colección es de solo lectura.</summary>
    public IReadOnlyList<ExportKind> Kinds { get; }

    /// <summary>Formato de exportación elegido.</summary>
    [ObservableProperty]
    private ExportKind kind;

    /// <summary>Carpeta destino o fichero PDF; se propone «Imágenes\Argos\título».</summary>
    [ObservableProperty]
    private string target;

    /// <summary>Lado largo máximo de los JPG; null para el tamaño original.</summary>
    [ObservableProperty]
    private int? maxLongSide = 2048;

    /// <summary>Patrón del nombre de los JPG.</summary>
    [ObservableProperty]
    private NamePattern names;

    /// <summary>Escribe también un XMP al lado de cada JPG.</summary>
    [ObservableProperty]
    private bool withXmp;

    /// <summary>Título del álbum o de la hoja de contactos.</summary>
    [ObservableProperty]
    private string title;

    /// <summary>Columnas de la hoja de contactos.</summary>
    [ObservableProperty]
    private int columns = 6;

    /// <summary>Resumen legible de lo que se va a exportar.</summary>
    public string Summary
    {
        get
        {
            string count = _photoIds.Count == 1 ? "1 foto" : $"{_photoIds.Count} fotos";
            return $"{count} · unos {MemorySupport.FormatSize(EstimatedBytes())}";
        }
    }

    /// <summary>Progreso de la exportación en curso, o null.</summary>
    public ExportProgress? Progress { get => _progress; private set => SetProperty(ref _progress, value); }

    private ExportProgress? _progress;

    /// <summary>Exporta con las opciones actuales.</summary>
    [RelayCommand]
    private async Task ExportAsync()
    {
        if (_services.Session is not { } session)
        {
            _services.Dialogs.ShowError("No hay ninguna colección abierta", "Abre una colección antes de exportar.");
            return;
        }

        if (Kind == ExportKind.Xmp && session.ReadOnly)
        {
            _services.Dialogs.ShowError("No se puede exportar el XMP",
                "La colección está abierta en solo lectura. Desmarca \"Solo lectura\" para exportar el XMP.");
            return;
        }

        _cts = new CancellationTokenSource();
        Progress = null;
        var progress = new CallbackProgress<ExportProgress>(value => MemorySupport.Post(() => Progress = value));

        try
        {
            ExportResult result = Kind switch
            {
                ExportKind.Jpeg => await new JpegExporter(session).ExportAsync(_photoIds,
                    new JpegExportOptions(Target, MaxLongSide, JpegQuality, Names, WithXmp), progress, _cts.Token),
                ExportKind.ContactSheet => await new ContactSheetPdf(session).CreateAsync(_photoIds,
                    new ContactSheetOptions(EnsurePdf(Target), Title, Columns), progress, _cts.Token),
                ExportKind.Album => await new AlbumPdf(session).CreateAsync(_photoIds,
                    new AlbumOptions(EnsurePdf(Target), Title, null), progress, _cts.Token),
                ExportKind.Xmp => await new XmpWriter(session).WriteMirrorAsync(_photoIds, progress, _cts.Token),
                _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "Formato de exportación desconocido."),
            };

            if (result.Failed == 0)
            {
                string photos = result.Written == 1 ? "1 foto" : $"{result.Written} fotos";
                _services.Dialogs.Toast($"Hecho: {photos}", "Abrir carpeta", () => OpenFolder(result.TargetPath));
            }
            else
            {
                _services.Dialogs.ShowError("La exportación terminó con errores", string.Join(Environment.NewLine, result.Errors));
            }
        }
        catch (OperationCanceledException)
        {
            // Cancelar no es un error.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No se ha podido exportar", ex.Message);
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
        }
    }

    /// <summary>Cancela la exportación en curso.</summary>
    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    partial void OnKindChanged(ExportKind value) => OnPropertyChanged(nameof(Summary));

    partial void OnMaxLongSideChanged(int? value) => OnPropertyChanged(nameof(Summary));

    private long EstimatedBytes()
    {
        if (Kind == ExportKind.Jpeg && MaxLongSide is int side)
            return _photoIds.Count * (long)side * side * BytesPerPixel / JpegEstimateCompression;

        return _sourceBytes;
    }

    /// <summary>
    /// Lee el tamaño de las fotos de la base en segundo plano: el resumen se consulta desde la
    /// interfaz y no debe tocar SQLite en el hilo de interfaz.
    /// </summary>
    private void MeasureSourceBytes()
    {
        if (_services.Session is not { } session || _photoIds.Count == 0)
            return;

        long[] ids = _photoIds.ToArray();
        _ = Task.Run(() =>
        {
            try
            {
                _sourceBytes = _services.TryWithDatabase(s =>
                {
                    long total = 0;
                    foreach (long id in ids)
                    {
                        if (s.Db.Catalog.GetPhoto(id) is { } photo)
                            total += photo.Size;
                    }

                    return total;
                });

                MemorySupport.Post(() => OnPropertyChanged(nameof(Summary)));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceWarning($"No se pudo medir el tamaño a exportar: {ex.Message}");
            }
        });
    }

    private string ProposedTarget(string proposedTitle)
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Argos", Sanitize(proposedTitle));
        return folder;
    }

    private static string EnsurePdf(string target) =>
        target.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? target : target + ".pdf";

    private static string Sanitize(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var buffer = new System.Text.StringBuilder(name.Length);
        foreach (char character in name)
            buffer.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
        string cleaned = buffer.ToString().Trim();
        return cleaned.Length == 0 ? "Exportes" : cleaned;
    }

    private void OpenFolder(string path)
    {
        try
        {
            string directory = Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;
            Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No se ha podido abrir la carpeta", ex.Message);
        }
    }
}
