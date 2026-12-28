using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Argos.App.Common;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Settings;

/// <summary>
/// Diálogo de ajustes: apariencia, uso, editor externo, carpetas ignoradas, copia de seguridad
/// y ubicación del motor. Los cambios se aplican al momento.
/// </summary>
public partial class SettingsViewModel : ObservableObject, IDisposable
{
    private readonly AppServices _services;
    private bool _loading;

    /// <summary>Crea el ViewModel del diálogo de ajustes.</summary>
    public SettingsViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Whisper = new WhisperModelViewModel(services.WhisperModel, services.Dispatcher);

        _loading = true;
        theme = services.Settings.Theme;
        organizeMode = services.Settings.OrganizeMode;
        autoDetectFaces = services.Settings.AutoDetectFaces;
        rememberLayoutPerCollection = services.Settings.RememberLayoutPerCollection;
        reopenLastPhotoPerCollection = services.Settings.ReopenLastPhotoPerCollection;
        playAudioWhenOpeningPhoto = services.Settings.PlayAudioWhenOpeningPhoto;
        externalEditorPath = services.Settings.ExternalEditorPath;
        exifToolPath = services.Settings.ExifToolPath;
        enginePath = services.Settings.EnginePath;
        modelsPath = services.Settings.ModelsPath;
        _loading = false;

        LoadIgnoredFolders();
        _ = LoadDeviceAsync();
    }

    /// <summary>Sección «Transcripción de voz»: estado y acciones de la descarga del modelo.</summary>
    public WhisperModelViewModel Whisper { get; }

    /// <summary>Al abrir, lleva la vista a la sección de transcripción (clic en la barra de estado).</summary>
    public bool StartInTranscription { get; set; }

    /// <summary>Tema visual elegido.</summary>
    [ObservableProperty]
    private ThemeChoice theme;

    /// <summary>Muestra las herramientas de organización.</summary>
    [ObservableProperty]
    private bool organizeMode;

    /// <summary>Busca las caras de las fotos nuevas en segundo plano.</summary>
    [ObservableProperty]
    private bool autoDetectFaces;

    /// <summary>Recuerda ventana y divisores en cada colección.</summary>
    [ObservableProperty]
    private bool rememberLayoutPerCollection;

    /// <summary>Al reabrir una colección, vuelve a la última foto vista.</summary>
    [ObservableProperty]
    private bool reopenLastPhotoPerCollection;

    /// <summary>Reproduce la primera nota de audio al abrir una foto, si el reproductor está abierto.</summary>
    [ObservableProperty]
    private bool playAudioWhenOpeningPhoto;

    /// <summary>Ruta del editor externo, o null para el predeterminado de Windows.</summary>
    [ObservableProperty]
    private string? externalEditorPath;

    /// <summary>Ruta de `exiftool.exe`, o null para buscarlo junto a Argos.exe, digiKam o PATH.</summary>
    [ObservableProperty]
    private string? exifToolPath;

    /// <summary>Ruta de `argos-engine.exe`, o null para el valor por defecto.</summary>
    [ObservableProperty]
    private string? enginePath;

    /// <summary>Ruta de la carpeta de modelos, o null para el valor por defecto.</summary>
    [ObservableProperty]
    private string? modelsPath;

    /// <summary>Nombres de carpeta que el escaneo ignora en esta colección.</summary>
    public ObservableCollection<string> IgnoredFolders { get; } = new();

    /// <summary>Las carpetas ignoradas se pueden editar: no están en una colección de solo lectura.</summary>
    public bool IgnoredFoldersEnabled => _services.Session is not { ReadOnly: true };

    /// <summary>Se puede restaurar una copia: la colección está abierta para escritura.</summary>
    public bool RestoreBackupEnabled => _services.Session is { ReadOnly: false };

    /// <summary>Opciones de tema para el desplegable.</summary>
    public IReadOnlyList<ThemeChoice> ThemeChoices { get; } = Enum.GetValues<ThemeChoice>();

    /// <summary>Versión de Argos, leída de la asamblea.</summary>
    public string VersionText
    {
        get
        {
            Version? version = typeof(SettingsViewModel).Assembly.GetName().Version;
            return version is null ? "Argos" : $"Argos {version.Major}.{version.Minor}";
        }
    }

    /// <summary>Dispositivo del motor, o un aviso si no está disponible.</summary>
    [ObservableProperty]
    private string deviceText = "Comprobando el motor…";

    /// <summary>Se dispara cuando la vista debe cerrar el diálogo.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>Cierra el diálogo.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Elige el ejecutable del editor externo.</summary>
    [RelayCommand]
    private void ChooseEditor()
    {
        string? path = _services.Dialogs.PickOpenFile("Elige el editor externo", "Programas (*.exe)|*.exe");
        if (path is not null)
            ExternalEditorPath = path;
    }

    /// <summary>Vuelve al editor predeterminado de Windows.</summary>
    [RelayCommand]
    private void ClearEditor() => ExternalEditorPath = null;

    /// <summary>Elige el ejecutable de ExifTool.</summary>
    [RelayCommand]
    private void ChooseExifTool()
    {
        string? path = _services.Dialogs.PickOpenFile("Elige exiftool.exe", "Programas (*.exe)|*.exe");
        if (path is not null)
            ExifToolPath = path;
    }

    /// <summary>Vuelve a buscar ExifTool junto a Argos.exe, digiKam o PATH.</summary>
    [RelayCommand]
    private void ClearExifTool() => ExifToolPath = null;

    /// <summary>Elige el ejecutable del motor.</summary>
    [RelayCommand]
    private void ChooseEngine()
    {
        string? path = _services.Dialogs.PickOpenFile("Elige argos-engine.exe", "Programas (*.exe)|*.exe");
        if (path is not null)
            EnginePath = path;
    }

    /// <summary>Elige la carpeta de modelos.</summary>
    [RelayCommand]
    private void ChooseModels()
    {
        string? path = _services.Dialogs.PickFolder("Elige la carpeta de modelos");
        if (path is not null)
            ModelsPath = path;
    }

    /// <summary>Añade una carpeta a la lista de ignoradas.</summary>
    [RelayCommand(CanExecute = nameof(CanEditIgnoredFolders))]
    private void AddIgnoredFolder()
    {
        if (!CanEditIgnoredFolders())
            return;

        string? name = _services.Dialogs.Prompt("Carpeta ignorada", "Nombre de la carpeta", null, IgnoredFolders);
        if (string.IsNullOrWhiteSpace(name))
            return;

        string trimmed = name.Trim();
        if (IgnoredFolders.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            return;

        IgnoredFolders.Add(trimmed);
        SaveIgnoredFolders();
    }

    /// <summary>Quita una carpeta de la lista de ignoradas.</summary>
    [RelayCommand(CanExecute = nameof(CanRemoveIgnoredFolder))]
    private void RemoveIgnoredFolder(string? name)
    {
        if (!CanEditIgnoredFolders() || name is null)
            return;
        if (IgnoredFolders.Remove(name))
            SaveIgnoredFolders();
    }

    /// <summary>Restaura la copia de seguridad más reciente de la colección.</summary>
    [RelayCommand(CanExecute = nameof(CanRestoreBackup))]
    private async Task RestoreBackupAsync()
    {
        CollectionSession? session = _services.Session;
        if (session is null || session.ReadOnly || !CanRestoreBackup())
            return;

        IReadOnlyList<string> backups = CollectionProbe.ListBackups(session.RootPath);
        if (backups.Count == 0)
        {
            _services.Dialogs.ShowError("No hay copias", "Esta colección todavía no tiene copias de seguridad.");
            return;
        }

        string when = File.GetLastWriteTime(backups[0]).ToString("g");
        bool confirmed = _services.Dialogs.Confirm("Restaurar copia de seguridad",
            $"Se recuperará la copia del {when}. Los cambios posteriores se perderán. Las fotos no se ven afectadas.",
            "Restaurar", danger: true);
        if (!confirmed)
            return;

        string rootPath = session.RootPath;
        await _services.CloseCollectionAsync();
        CollectionProbe.RestoreBackup(rootPath, backups[0]);
        await _services.OpenCollectionAsync(rootPath);
    }

    partial void OnThemeChanged(ThemeChoice value) => Update(s => s with { Theme = value });

    partial void OnOrganizeModeChanged(bool value) => Update(s => s with { OrganizeMode = value });

    partial void OnAutoDetectFacesChanged(bool value) => Update(s => s with { AutoDetectFaces = value });

    partial void OnRememberLayoutPerCollectionChanged(bool value) =>
        Update(s => s with { RememberLayoutPerCollection = value });

    partial void OnReopenLastPhotoPerCollectionChanged(bool value) =>
        Update(s => s with { ReopenLastPhotoPerCollection = value });

    partial void OnPlayAudioWhenOpeningPhotoChanged(bool value) =>
        Update(s => s with { PlayAudioWhenOpeningPhoto = value });

    partial void OnExternalEditorPathChanged(string? value) => Update(s => s with { ExternalEditorPath = value });

    partial void OnExifToolPathChanged(string? value) => Update(s => s with { ExifToolPath = value });

    partial void OnEnginePathChanged(string? value) => Update(s => s with { EnginePath = value });

    partial void OnModelsPathChanged(string? value) => Update(s => s with { ModelsPath = value });

    private void Update(Func<AppSettings, AppSettings> change)
    {
        if (_loading)
            return;

        _services.UpdateSettings(change);
        if (Application.Current is { } application)
            ThemeManager.Apply(application, _services.Settings.Theme);
    }

    private void LoadIgnoredFolders()
    {
        IgnoredFolders.Clear();
        string? raw = _services.TryWithDatabase(session => session.Db.Catalog.GetSetting("ignored_folder_names"));
        if (string.IsNullOrWhiteSpace(raw))
            return;

        foreach (string name in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            IgnoredFolders.Add(name);
    }

    private bool CanEditIgnoredFolders() => IgnoredFoldersEnabled;

    private bool CanRemoveIgnoredFolder(string? name) => IgnoredFoldersEnabled;

    private bool CanRestoreBackup() => RestoreBackupEnabled;

    private void SaveIgnoredFolders()
    {
        if (_services.Session is null || !CanEditIgnoredFolders())
            return;

        _services.TryWithDatabase(session => session.Db.Catalog.SetSetting("ignored_folder_names", string.Join(';', IgnoredFolders)));
        // Cambiar las carpetas ignoradas obliga a volver a mirar qué hay en disco.
        _ = _services.RescanAsync();
    }

    private async Task LoadDeviceAsync()
    {
        try
        {
            var info = await _services.Engine.GetInfoAsync();
            DeviceText = string.IsNullOrWhiteSpace(info.Device) ? "Motor disponible" : info.Device;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DeviceText = "El motor no está disponible";
        }
    }

    /// <inheritdoc />
    public void Dispose() => Whisper.Dispose();
}
