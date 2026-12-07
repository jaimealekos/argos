using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.App.Printing;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Metadata;
using Argos.Core.Model;
using Argos.Core.Negatives;
using Argos.Core.Queries;
using Argos.Core.Scanning;
using Argos.Core.Settings;
using Argos.Core.Storage;
using Microsoft.Web.WebView2.Core;

namespace Argos.App.Negatives;

/// <summary>
/// Pestaña Negativos: carga una copia literal de Almendros en un WebView2 y le inyecta
/// el puente que reenvía sus órdenes al anfitrión. Antes de cargar sincroniza los carretes con las
/// subcarpetas de la colección.
/// </summary>
public partial class NegativesView : UserControl, IScreenActivation, IDisposable
{
    private static readonly string DefaultImportPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "almendros.json");

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private const string BridgeScript = """
        (function () {
          var pending = new Map();
          var sequence = 0;
          window.__TAURI__ = {
            core: {
              invoke: function (command, args) {
                return new Promise(function (resolve, reject) {
                  var id = 'argos-' + (++sequence);
                  pending.set(id, { resolve: resolve, reject: reject });
                  window.chrome.webview.postMessage({ id: id, cmd: command, args: args || {} });
                });
              }
            }
          };
          window.chrome.webview.addEventListener('message', function (event) {
            var data = event.data || {};
            var entry = pending.get(data.id);
            if (!entry) return;
            pending.delete(data.id);
            if (data.error) entry.reject(new Error(data.error));
            else entry.resolve(data.result === undefined ? null : data.result);
          });
        })();
        """;

    private readonly AppServices _services;
    private readonly string _collectionRoot;
    private readonly NegativesHost _host;
    private readonly NegativesFolderSync _folderSync;
    private readonly ThumbnailService _thumbnailService;
    private readonly SemaphoreSlim _folderChangesGate = new(1, 1);
    private bool _pageLoaded;
    private bool _disposed;
    private bool _scanWasRunning;

    /// <summary>Crea la vista para la colección abierta.</summary>
    public NegativesView(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        CollectionSession session = services.Session
            ?? throw new InvalidOperationException("La pantalla Negativos necesita una colección abierta.");
        _collectionRoot = session.RootPath;
        _thumbnailService = new ThumbnailService(session.Thumbs);
        _folderSync = new NegativesFolderSync(services, _collectionRoot);
        NegativesService? service = services.Negatives;
        _host = new NegativesHost(_collectionRoot, HostFor(_collectionRoot))
        {
            LoadData = service is not null ? service.Load : _folderSync.Load,
            ReadOnly = session.ReadOnly,
            PostEvent = PostJson,
            OpenFolder = OpenFolder,
            FocusSearch = FocusSearch,
            FindThumbnail = FindThumbnail,
            ReadThumbnail = ReadThumbnail,
            StoreThumbnail = StoreThumbnail,
            ReadRollPhotos = ReadRollPhotos,
            ApplyTaken = ApplyTaken,
            SaveFilmToPhotos = SaveFilmToPhotosAsync,
            PrintContactSheet = PrintContactSheetAsync,
            StartInterview = StartRollInterviewAsync,
            Refresh = service is not null ? service.RefreshAsync : null,
        };
        if (service is not null)
            service.SearchSink = _host.SendSearch;
        InitializeComponent();
        Loaded += OnLoaded;
        _services.SettingsChanged += OnSettingsChanged;
        _services.CurrentScanChanged += OnCurrentScanChanged;
        _services.FolderChangesApplied += OnFolderChangesApplied;
    }

    private string DataDirectory => Path.Combine(_collectionRoot, "_argos", "almendros");

    private string DataFile => Path.Combine(DataDirectory, AlmendrosStore.DataFileName);

    /// <summary>Una colección de solo lectura no toca `almendros.json` ni lo sincroniza.</summary>
    private bool IsReadOnlyCollection => _services.Session?.ReadOnly == true;

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed || _pageLoaded)
            return;

        try
        {
            if (!File.Exists(DataFile))
            {
                ShowImportPanel();
                return;
            }

            await LoadPageAsync();
            OpenPendingRoll();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFailure("No puedo abrir la pestaña Negativos", ex);
        }
    }

    /// <summary>
    /// Consume la ficha de carrete que pidió la barra de búsqueda u otro módulo. La página acaba de
    /// empezar a cargar: se encola y la manda NavigationCompleted.
    /// </summary>
    private void OpenPendingRoll()
    {
        if (_services.Navigation.TakePendingNegativesRoll() is { } rollId)
            _host.QueueRoll(rollId);
    }

    private void ShowImportPanel()
    {
        ImportPanel.Visibility = Visibility.Visible;
        ProposedPath.Text = File.Exists(DefaultImportPath)
            ? $"Ruta propuesta: {DefaultImportPath}"
            : $"No encuentro {DefaultImportPath}. Elige el fichero de Almendros que quieras copiar.";
    }

    /// <summary>Al volver a la pestaña: sincroniza los carretes y recarga la página (§3).</summary>
    public void OnActivated() => _ = RefreshOnActivationAsync();

    private async Task RefreshOnActivationAsync()
    {
        if (_disposed)
            return;

        try
        {
            // Se recarga la página justo después: mandarlo ya lo borraba la recarga. Queda en cola y
            // lo envía NavigationCompleted.
            if (_services.Navigation.TakePendingNegativesRoll() is { } rollId)
                _host.QueueRoll(rollId);

            if (!File.Exists(DataFile))
            {
                ShowImportPanel();
                return;
            }

            if (!_pageLoaded)
            {
                await LoadPageAsync();
                return;
            }

            if (!IsReadOnlyCollection)
            {
                await Task.Run(() => AlmendrosSync.SyncFromFolders(_collectionRoot));
                RefreshNegatives();
            }
            ImportPanel.Visibility = Visibility.Collapsed;
            Browser.CoreWebView2?.Reload();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFailure("No puedo actualizar los negativos", ex);
        }
    }

    private async void OnImportClick(object sender, RoutedEventArgs e)
    {
        string? source = File.Exists(DefaultImportPath)
            ? DefaultImportPath
            : PickImportFile();
        if (source is not null)
            await ImportAsync(source);
    }

    private async void OnChooseClick(object sender, RoutedEventArgs e)
    {
        string? source = PickImportFile();
        if (source is not null)
            await ImportAsync(source);
    }

    private async void OnEmptyClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ImportPanel.Visibility = Visibility.Collapsed;
            await LoadPageAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFailure("No puedo abrir la pestaña Negativos", ex);
        }
    }

    private string? PickImportFile() => _services.Dialogs.PickOpenFile(
        "Elige el fichero de Almendros", "Almendros (*.json)|*.json|Todos (*.*)|*.*",
        File.Exists(DefaultImportPath) ? Path.GetDirectoryName(DefaultImportPath) : null);

    private async Task ImportAsync(string source)
    {
        try
        {
            AlmendrosImportResult result = AlmendrosImport.Import(source, _collectionRoot);
            ShowImportSummary(result);
            ImportPanel.Visibility = Visibility.Collapsed;
            await LoadPageAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFailure("No puedo importar los carretes", ex);
        }
    }

    private void ShowImportSummary(AlmendrosImportResult result)
    {
        var lines = new List<string>();
        if (result.Renamed.Count > 0)
        {
            lines.Add("Códigos ajustados a las carpetas:");
            lines.AddRange(result.Renamed.Select(rename => $"  {rename.OldCode} → {rename.NewCode}"));
        }

        if (result.AddedFolders.Count > 0)
        {
            lines.Add("Carpetas con carrete nuevo:");
            lines.AddRange(result.AddedFolders.Select(folder => "  " + folder));
        }

        if (result.CarretesWithoutFolder.Count > 0)
        {
            lines.Add("Carretes sin carpeta (se quedan como están):");
            lines.AddRange(result.CarretesWithoutFolder.Select(code => "  " + code));
        }

        string text = lines.Count == 0
            ? "No había nada que ajustar: los códigos ya coincidían con las carpetas."
            : string.Join(Environment.NewLine, lines);

        _services.Dialogs.ShowInfo("Importación de Almendros", text);
    }

    private async Task LoadPageAsync()
    {
        if (File.Exists(DataFile) && !IsReadOnlyCollection)
        {
            AlmendrosSyncResult sync = AlmendrosSync.SyncFromFolders(_collectionRoot);
            if (sync.Changed)
                Trace.TraceInformation($"Almendros: añadidos {sync.AddedFolders.Count} carretes desde las carpetas.");
            RefreshNegatives();
        }

        await EnsureWebViewAsync();
        ImportPanel.Visibility = Visibility.Collapsed;
        string host = HostFor(_collectionRoot);
        CoreWebView2 core = Browser.CoreWebView2
            ?? throw new InvalidOperationException("WebView2 no se ha inicializado.");
        core.Navigate($"https://{host}/index.html");
        _pageLoaded = true;
        _host.Ready = true;
    }

    private async Task EnsureWebViewAsync()
    {
        if (Browser.CoreWebView2 is not null)
            return;

        string pageFolder = Path.Combine(AppContext.BaseDirectory, "Negatives", "almendros");
        string page = Path.Combine(pageFolder, "index.html");
        if (!File.Exists(page))
        {
            throw new FileNotFoundException(
                $"Falta la copia de Almendros en «{page}». Vuelve a instalar Argos o comprueba que " +
                "la carpeta Negatives\\almendros se ha copiado junto al programa.", page);
        }

        string userData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Argos", "WebView2");
        CoreWebView2Environment environment = await CoreWebView2Environment.CreateAsync(userDataFolder: userData);
        await Browser.EnsureCoreWebView2Async(environment);
        CoreWebView2 core = Browser.CoreWebView2
            ?? throw new InvalidOperationException("WebView2 no se ha inicializado.");

        string host = HostFor(_collectionRoot);
        core.SetVirtualHostNameToFolderMapping(host, pageFolder, CoreWebView2HostResourceAccessKind.Allow);
        core.Profile.PreferredColorScheme = PreferredColorScheme();
        core.AddWebResourceRequestedFilter(
            $"https://{NegativesHost.ThumbnailHost(host)}/argos/*", CoreWebView2WebResourceContext.All);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(ArgosScript());
        await core.AddScriptToExecuteOnDocumentCreatedAsync(BridgeScript);
        core.WebMessageReceived += OnWebMessageReceived;
        core.WebResourceRequested += OnWebResourceRequested;
        core.NavigationStarting += OnNavigationStarting;
        core.NavigationCompleted += OnNavigationCompleted;
        core.NewWindowRequested += OnNewWindowRequested;
    }

    /// <summary>Solo se navega dentro del host de esta colección; lo demás se cancela.</summary>
    internal static bool IsAllowedNavigation(string uri, string host)
    {
        if (string.Equals(uri, "about:blank", StringComparison.OrdinalIgnoreCase))
            return true;

        return Uri.TryCreate(uri, UriKind.Absolute, out Uri? parsed) &&
               parsed.Scheme == Uri.UriSchemeHttps &&
               string.Equals(parsed.Host, host, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Al terminar de cargar, manda la ficha que la barra de búsqueda dejó pendiente.</summary>
    private void OnNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (e.IsSuccess)
            _host.FlushPending();
    }

    private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (IsAllowedNavigation(e.Uri, HostFor(_collectionRoot)))
            return;

        e.Cancel = true;
        Trace.TraceWarning($"Almendros intentó navegar fuera de su host: {e.Uri}");
    }

    private void OnNewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // Las ventanas nuevas no se abren: los enlaces externos pasan por abre_enlace.
        e.Handled = true;
        Trace.TraceWarning($"Almendros intentó abrir una ventana nueva: {e.Uri}");
    }

    /// <summary>Host propio de cada colección: localStorage e IndexedDB de Almendros no se mezclan.</summary>
    internal static string HostFor(string collectionRoot)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(collectionRoot).ToLowerInvariant()));
        return "c" + Convert.ToHexString(hash).ToLowerInvariant()[..8] + ".almendros.argos";
    }

    private CoreWebView2PreferredColorScheme PreferredColorScheme()
    {
        bool dark = _services.Settings.Theme == ThemeChoice.Dark
            || (_services.Settings.Theme == ThemeChoice.System && ThemeManager.SystemPrefersDark());
        return dark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        string id = string.Empty;
        try
        {
            using JsonDocument message = JsonDocument.Parse(e.WebMessageAsJson);
            JsonElement root = message.RootElement;
            id = root.TryGetProperty("id", out JsonElement idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
            string command = root.TryGetProperty("cmd", out JsonElement commandElement)
                ? commandElement.GetString() ?? string.Empty
                : string.Empty;
            JsonObject? arguments = root.TryGetProperty("args", out JsonElement argsElement) &&
                                    argsElement.ValueKind == JsonValueKind.Object
                ? JsonNode.Parse(argsElement.GetRawText()) as JsonObject
                : new JsonObject();

            var bridge = new AlmendrosBridge(new AlmendrosStore(DataDirectory))
            {
                ExportText = ExportTextAsync,
                OpenLink = OpenLinkAsync,
                HostCommand = _host.InvokeAsync,
            };
            JsonNode? result = await bridge.InvokeAsync(command, arguments);
            PostResult(id, result, error: null);
            if (command == "escribe_texto" && IsAlmendrosData(arguments))
                RefreshNegatives();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Orden de Negativos fallida: {ex.Message}");
            PostResult(id, result: null, error: ex.Message);
        }
    }

    private void PostResult(string id, JsonNode? result, string? error)
    {
        if (_disposed || Browser.CoreWebView2 is null)
            return;

        var payload = new Dictionary<string, object?> { ["id"] = id };
        if (error is null)
            payload["result"] = result;
        else
            payload["error"] = error;
        Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(payload));
    }

    private Task<bool> ExportTextAsync(string name, string text)
    {
        string extension = Path.GetExtension(name).ToLowerInvariant();
        string filter = extension switch
        {
            ".json" => "JSON (*.json)|*.json",
            ".csv" => "CSV (*.csv)|*.csv",
            _ => "Todos (*.*)|*.*",
        };

        string? path = _services.Dialogs.PickSaveFile("Guardar copia de Almendros", filter, name);
        if (path is null)
            return Task.FromResult(false);

        WriteExportedText(path, text);
        return Task.FromResult(true);
    }

    /// <summary>Escribe la copia exportada en UTF-8 sin BOM, como el resto de Almendros.</summary>
    internal static void WriteExportedText(string path, string text) =>
        File.WriteAllText(path, text, Utf8NoBom);

    private static Task OpenLinkAsync(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    /// <summary>
    /// Al terminar un escaneo de la colección se actualiza almendros.json con las carpetas nuevas.
    /// La página se recargará la próxima vez que se entre (no se interrumpe una ficha en edición).
    /// </summary>
    private void OnCurrentScanChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        if (_services.CurrentScan is { FilesSeen: > 0 })
        {
            _scanWasRunning = true;
            return;
        }

        if (!_scanWasRunning)
            return;

        _scanWasRunning = false;
        _ = Task.Run(async () =>
        {
            try
            {
                if (!IsReadOnlyCollection)
                {
                    AlmendrosSync.SyncFromFolders(_collectionRoot);
                    RefreshNegatives();
                }
                await DispatchAsync([NegativesHost.EventoDatosCambiados()], renamed: false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo sincronizar los carretes después del escaneo: {ex.Message}");
            }
        });
    }

    /// <summary>Relee el enlace de los carretes tras tocar almendros.json o las carpetas.</summary>
    private void RefreshNegatives()
    {
        if (_services.Negatives is { } service)
        {
            BackgroundTask.Run(service.RefreshAsync(), _services,
                "No puedo actualizar los negativos", "El enlace de los carretes no se ha actualizado");
        }
    }

    private static bool IsAlmendrosData(JsonObject? arguments) =>
        arguments?["relativa"] is JsonValue value &&
        value.TryGetValue(out string? relative) &&
        string.Equals(relative, AlmendrosStore.DataFileName, StringComparison.OrdinalIgnoreCase);

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        // Ajustes avisa antes de que ThemeManager cambie el diccionario: el tema se lee después.
        Dispatcher? dispatcher = Application.Current?.Dispatcher ?? _services.Dispatcher;
        if (dispatcher is null)
        {
            ApplyThemeChange();
            return;
        }

        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyThemeChange));
    }

    private void ApplyThemeChange()
    {
        if (_disposed || Browser.CoreWebView2 is null)
            return;

        Browser.CoreWebView2.Profile.PreferredColorScheme = PreferredColorScheme();
        if (_pageLoaded)
            PostJson(NegativesHost.EventoTema(ThemeName(), ThemeVariables()));
    }

    /// <summary>
    /// Cada lote del vigilante: los renombrados de primer nivel los sigue el carrete y las carpetas
    /// nuevas se sincronizan. La página recibe los eventos de enlace si está abierta.
    /// </summary>
    private void OnFolderChangesApplied(object? sender, FolderChangeBatch batch)
    {
        if (_disposed)
            return;

        _ = Task.Run(() => ApplyFolderChangesAsync(batch));
    }

    private async Task ApplyFolderChangesAsync(FolderChangeBatch batch)
    {
        await _folderChangesGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await ApplyFolderChangesCoreAsync(batch).ConfigureAwait(false);
        }
        finally
        {
            _folderChangesGate.Release();
        }
    }

    private async Task ApplyFolderChangesCoreAsync(FolderChangeBatch batch)
    {
        IReadOnlyList<JsonObject> events = await Task.Run(() => _folderSync.Apply(batch)).ConfigureAwait(false);
        RefreshNegatives();
        if (events.Count == 0)
            return;

        bool renamed = events.Any(item => (string?)item["evento"] == "enlace" &&
            (string?)item["tipo"] == "renombrado");
        await DispatchAsync(events, renamed).ConfigureAwait(false);
    }

    private async Task DispatchAsync(IReadOnlyList<JsonObject> events, bool renamed)
    {
        System.Windows.Threading.Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        await dispatcher.InvokeAsync(() =>
        {
            if (_disposed)
                return;

            if (_pageLoaded && Browser.CoreWebView2 is not null)
            {
                foreach (JsonObject evento in events)
                    PostJson(evento);
                return;
            }

            if (renamed)
                _services.Dialogs.Toast("Un carrete ha seguido a su carpeta.");
        });
    }

    private void OpenFolder(string folder, long? firstPhotoId) =>
        _services.Navigation.ToBrowser(new BrowserNavigation
        {
            Filter = new PhotoFilter { FolderRelPaths = [folder] },
            SelectPhotoId = firstPhotoId,
        });

    /// <summary>Manda a la página el texto de la caja de búsqueda de Argos.</summary>
    public void SendSearch(string texto) => _host.SendSearch(texto);

    /// <summary>Abre la ficha de un carrete; si la página no está lista, queda pendiente.</summary>
    public void OpenRoll(string id) => _host.OpenRoll(id);

    private void FocusSearch()
    {
        if (Window.GetWindow(this)?.DataContext is ShellViewModel shell)
            shell.FocusSearchCommand.Execute(null);
    }

    private NegativesThumbnail? FindThumbnail(long photoId) =>
        _services.TryWithDatabase(session =>
        {
            Photo? photo = session.Db.Catalog.GetPhoto(photoId);
            return photo is null
                ? null
                : new NegativesThumbnail(
                    photo.MtimeUtc, RelPath.ToAbsolute(session.RootPath, photo.RelPath), photo.Missing);
        });

    private byte[]? ReadThumbnail(long photoId, long mtimeUtc)
    {
        lock (CatalogGate.Lock)
            return _thumbnailService.TryGetCached(photoId, mtimeUtc);
    }

    private void StoreThumbnail(long photoId, long mtimeUtc, byte[] jpeg)
    {
        lock (CatalogGate.Lock)
        {
            CollectionSession? session = _services.Session;
            if (session is null || session.ReadOnly)
                return;
            session.Thumbs.Put(photoId, jpeg, mtimeUtc);
        }
    }

    /// <summary>Fotos de la carpeta del carrete y sus subcarpetas, en orden natural.</summary>
    private IReadOnlyList<RollPhotoEntry> ReadRollPhotos(string folderRelPath) =>
        _services.TryWithDatabase(session =>
        {
            Folder? folder = session.Db.Catalog.GetFolder(folderRelPath);
            return folder is null
                ? Array.Empty<RollPhotoEntry>()
                : session.Db.Catalog.GetPhotosInFolder(folder.Id, recursive: true)
                    .Where(photo => !photo.Missing)
                    .Select(photo => new RollPhotoEntry(photo.Id, photo.FileName, photo.Taken))
                    .ToArray();
        }) ?? Array.Empty<RollPhotoEntry>();

    /// <summary>Pone la fecha del carrete (deshacible) y deja la escritura en la cola de metadatos.</summary>
    private void ApplyTaken(IReadOnlyList<long> ids, string taken)
    {
        if (!_services.TryWithDatabase(session => session.Db.Catalog.SetTaken(ids, taken)))
        {
            throw new InvalidOperationException(
                "No puedo cambiar la fecha: la colección no está disponible o se está cerrando.");
        }

        _services.Metadata?.NotifyPendingChanged();
        _services.Dialogs.Toast($"Fecha puesta en {ids.Count} fotos", "Deshacer", UndoDates);
    }

    private void UndoDates()
    {
        bool undone = _services.TryWithDatabase(
            (Action<CollectionSession>)(session => session.Db.Undo.Undo()));
        if (undone)
            _services.Metadata?.NotifyPendingChanged();
    }

    /// <summary>Escribe cámara, película y forzado en el XMP de cada foto, con respaldo previo.</summary>
    private async Task<IReadOnlyList<string>> SaveFilmToPhotosAsync(RollLink roll)
    {
        CollectionSession session = _services.Session
            ?? throw new InvalidOperationException("No hay una colección abierta.");
        if (session.ReadOnly)
            throw new InvalidOperationException("La colección está abierta en solo lectura; no se escriben las fotos.");

        string? exe = ExifToolLocator.Find(_services.Settings.ExifToolPath);
        if (exe is null)
        {
            throw new InvalidOperationException(
                "No encuentro ExifTool. Indica su ruta en Ajustes y vuelve a intentarlo.");
        }

        string config = Path.Combine(AppContext.BaseDirectory, "exiftool", RollXmp.ConfigFileName);
        if (!File.Exists(config))
        {
            throw new InvalidOperationException(
                $"Falta «{config}». Vuelve a instalar Argos o copia argos.config junto a ExifTool.");
        }

        IReadOnlyList<Photo> rollPhotos = _services.TryWithDatabase(db =>
        {
            Folder? folder = db.Db.Catalog.GetFolder(roll.FolderRelPath!);
            return folder is null
                ? Array.Empty<Photo>()
                : db.Db.Catalog.GetPhotosInFolder(folder.Id, recursive: true)
                    .Where(photo => !photo.Missing)
                    .ToArray();
        }) ?? Array.Empty<Photo>();

        await using var exifTool = new ExifToolProcess(exe, config);
        var writer = new RollXmpWriter(session, exifTool);
        return await writer.WriteAsync(roll, rollPhotos, CancellationToken.None);
    }

    /// <summary>Abre la hoja de contactos A4 del carrete en el diálogo de impresión de Argos.</summary>
    private async Task PrintContactSheetAsync(RollLink roll)
    {
        CollectionSession session = _services.Session
            ?? throw new InvalidOperationException("No hay una colección abierta.");
        IReadOnlyList<Photo> photos = _services.TryWithDatabase(db =>
        {
            Folder? folder = db.Db.Catalog.GetFolder(roll.FolderRelPath!);
            return folder is null
                ? Array.Empty<Photo>()
                : db.Db.Catalog.GetPhotosInFolder(folder.Id, recursive: true)
                    .Where(photo => !photo.Missing)
                    .ToArray();
        }) ?? Array.Empty<Photo>();

        if (photos.Count == 0)
        {
            _services.Dialogs.ShowInfo("Hoja de contactos",
                "La carpeta del carrete no tiene fotos; no hay nada que imprimir.");
            return;
        }

        (IReadOnlyList<BitmapSource?> images, int failed) =
            await Task.Run(() => PreloadContactImages(session, photos));
        if (failed > 0)
        {
            _services.Dialogs.ShowInfo("Hoja de contactos",
                $"{failed} de {photos.Count} miniaturas no se han podido cargar. " +
                "La hoja se imprimirá sin ellas.");
        }

        FixedDocument document = ContactSheet.Build(roll, photos, images);
        await PrintModule.PrintDocumentAsync(
            _services, document, $"Hoja de contactos · {roll.Code}", Window.GetWindow(this));
    }

    private static (IReadOnlyList<BitmapSource?> Images, int Failed) PreloadContactImages(
        CollectionSession session, IReadOnlyList<Photo> photos)
    {
        var images = new BitmapSource?[photos.Count];
        int failed = 0;
        for (int index = 0; index < photos.Count; index++)
        {
            try
            {
                images[index] = ImageLoader.Load(
                    RelPath.ToAbsolute(session.RootPath, photos[index].RelPath), 240,
                    photos[index].UserRotation);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                failed++;
                Trace.TraceWarning($"No puedo cargar «{photos[index].RelPath}» para la hoja de contactos: {ex.Message}");
            }
        }

        return (images, failed);
    }

    /// <summary>Va a Carpetas con la portada del carrete y empieza la entrevista si no está grabando.</summary>
    private async Task StartRollInterviewAsync(RollLink roll)
    {
        long? cover = _services.Negatives?.CoverPhotoId(roll);
        _services.Navigation.ToBrowser(new BrowserNavigation
        {
            Filter = new PhotoFilter { FolderRelPaths = [roll.FolderRelPath!] },
            SelectPhotoId = cover,
            OpenPreview = cover is not null,
        });

        if (!_services.Interview.IsRecording)
            await _services.Interview.ToggleAsync();
    }

    private bool IsDarkTheme() => _services.Settings.Theme == ThemeChoice.Dark
        || (_services.Settings.Theme == ThemeChoice.System && ThemeManager.SystemPrefersDark());

    private string ThemeName() => IsDarkTheme() ? "oscuro" : "claro";

    private IReadOnlyDictionary<string, string> ThemeVariables()
    {
        string? Brush(string key) =>
            Application.Current?.Resources[key] is SolidColorBrush solid
                ? $"#{solid.Color.R:X2}{solid.Color.G:X2}{solid.Color.B:X2}"
                : null;

        string font = (Application.Current?.Resources["Argos.Font.Text"] as FontFamily)?.Source
            ?? "Segoe UI";
        return NegativesHost.ThemeVariables(IsDarkTheme(), Brush, font);
    }

    /// <summary>Script que inyecta la configuración de Argos antes de cargar la página.</summary>
    private string ArgosScript()
    {
        var vars = new JsonObject();
        foreach (KeyValuePair<string, string> pair in ThemeVariables())
            vars[pair.Key] = pair.Value;

        var payload = new JsonObject
        {
            ["coleccion"] = _folderSync.CollectionName(),
            ["tema"] = ThemeName(),
            ["vars"] = vars,
        };
        return $"window.__ARGOS__ = {payload.ToJsonString()};";
    }

    /// <summary>Sirve las miniaturas de la página desde la caché de Argos; un id raro da 404.</summary>
    private async void OnWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (_disposed || Browser.CoreWebView2 is null)
            return;

        // Los argumentos del evento solo se pueden tocar en el hilo de interfaz: la dirección se lee
        // aquí. Leerla dentro de Task.Run lanzaba, el catch respondía 404 y ninguna miniatura
        // cargaba.
        string uri = e.Request.Uri;
        CoreWebView2Deferral deferral = e.GetDeferral();
        try
        {
            byte[]? jpeg = await Task.Run(() => _host.Thumbnail(uri)).ConfigureAwait(true);
            CoreWebView2? core = Browser.CoreWebView2;
            if (core is null)
                return;

            e.Response = jpeg is null
                ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty)
                : core.Environment.CreateWebResourceResponse(new MemoryStream(jpeg), 200, "OK",
                    "Content-Type: image/jpeg\r\nCache-Control: max-age=3600");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo servir la miniatura «{uri}»: {ex.Message}");
            CoreWebView2? core = Browser.CoreWebView2;
            if (core is not null)
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", string.Empty);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void PostJson(JsonObject json)
    {
        if (_disposed || Browser.CoreWebView2 is null)
            return;
        Browser.CoreWebView2.PostWebMessageAsJson(json.ToJsonString());
    }

    private void ShowFailure(string title, Exception ex)
    {
        _services.Dialogs.ShowError(title,
            $"{ex.Message} Comprueba que el runtime de WebView2 está instalado y que la colección " +
            "y su carpeta _argos\\almendros son accesibles.");
    }

    /// <summary>Libera el WebView2 al cerrar la colección (ScreenHost.Reset).</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.SettingsChanged -= OnSettingsChanged;
        _services.CurrentScanChanged -= OnCurrentScanChanged;
        _services.FolderChangesApplied -= OnFolderChangesApplied;
        Loaded -= OnLoaded;
        if (Browser.CoreWebView2 is not null)
        {
            Browser.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
            Browser.CoreWebView2.WebResourceRequested -= OnWebResourceRequested;
            Browser.CoreWebView2.NavigationStarting -= OnNavigationStarting;
            Browser.CoreWebView2.NavigationCompleted -= OnNavigationCompleted;
            Browser.CoreWebView2.NewWindowRequested -= OnNewWindowRequested;
        }
        Browser.Dispose();
    }
}
