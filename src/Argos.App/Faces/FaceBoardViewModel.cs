using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using Argos.App.Browser;
using Argos.App.Shell;
using Argos.Core.Collections;
using Argos.Core.Faces;
using Argos.Core.Model;
using Argos.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Argos.App.Faces;

/// <summary>
/// Mesa de agrupación de caras: lista de sugerencias y grupos sin nombre, rejilla de caras del
/// grupo elegido y acciones por lotes (confirmar, nombrar, quitar, ignorar), todas deshacibles.
/// </summary>
public partial class FaceBoardViewModel : ObservableObject
{
    private const double MinCropSize = 96;
    private const double MaxCropSize = 200;
    private const double DefaultCropSize = 128;
    private const double HighConfidence = 0.60;

    private readonly AppServices _services;
    private readonly ObservableCollection<BoardFaceItem> _faces = new();
    private readonly Dictionary<string, BoardGroup> _sourceByKey = new(StringComparer.Ordinal);

    private FaceBoard? _board;
    private BoardGroupItem? _loose;
    private int _facesGeneration;
    private int _reloadGeneration;
    private Task _faceLoad = Task.CompletedTask;
    private bool _hasAnyFaces;
    private string? _shownKey;
    private long[] _shownFaceIds = Array.Empty<long>();
    private bool _loadKeepsShownOrder;

    /// <summary>Crea la mesa sobre una colección abierta.</summary>
    public FaceBoardViewModel(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        cropSize = DefaultCropSize;
    }

    /// <summary>Sugerencias por persona, las de más caras primero.</summary>
    public ObservableCollection<BoardGroupItem> Suggestions { get; } = new();

    /// <summary>Grupos sin nombre, por tamaño.</summary>
    public ObservableCollection<BoardGroupItem> Clusters { get; } = new();

    /// <summary>Caras sueltas (sin sugerencia ni grupo), o null si no hay.</summary>
    public BoardGroupItem? Loose => _loose;

    /// <summary>
    /// Fila de las caras sueltas para la lista de la izquierda: 0 o 1 elemento, el mismo que
    /// <see cref="Loose"/> (docs/DISENO.md §15.5.1).
    /// </summary>
    public ObservableCollection<BoardGroupItem> LooseItems { get; } = new();

    /// <summary>Hay alguna sugerencia; si no, la sección enseña su línea de «vacío» (§15.5.2).</summary>
    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>Hay algún grupo sin nombre o cara suelta (§15.5.2).</summary>
    public bool HasUnnamedGroups => Clusters.Count > 0 || _loose is not null;

    /// <summary>Grupo elegido en la lista de la izquierda.</summary>
    [ObservableProperty]
    private BoardGroupItem? selectedGroup;

    /// <summary>Caras del grupo elegido, ordenadas de más a menos confianza.</summary>
    public IReadOnlyList<BoardFaceItem> Faces => _faces;

    /// <summary>Carpeta de la mesa; null significa toda la colección.</summary>
    [ObservableProperty]
    private string? folderScope;

    /// <summary>Tamaño del recorte de cara en píxeles (96–200).</summary>
    [ObservableProperty]
    private double cropSize;

    /// <summary>La colección permite editar (no es de solo lectura).</summary>
    public bool CanEdit => _services.Session is { ReadOnly: false };

    /// <summary>Hay caras seleccionadas en el grupo actual.</summary>
    public bool HasSelection => SelectedCount > 0;

    /// <summary>Número de caras seleccionadas del grupo actual.</summary>
    public int SelectedCount
    {
        get
        {
            int selected = 0;
            foreach (BoardFaceItem item in _faces)
            {
                if (item.IsSelected)
                    selected++;
            }
            return selected;
        }
    }

    /// <summary>El grupo elegido es una sugerencia por persona.</summary>
    public bool IsSuggestion => SelectedGroup?.Kind == BoardGroupKind.Suggestion;

    /// <summary>El grupo elegido es un grupo sin nombre.</summary>
    public bool IsCluster => SelectedGroup?.Kind == BoardGroupKind.Cluster;

    /// <summary>El grupo elegido son las caras sueltas.</summary>
    public bool IsLoose => SelectedGroup?.Kind == BoardGroupKind.Loose;

    /// <summary>«Sugerencias (24)».</summary>
    public string SuggestionsHeader => $"Sugerencias ({Suggestions.Count})";

    /// <summary>«Grupos sin nombre (310)», contando también las caras sueltas.</summary>
    public string ClustersHeader => $"Grupos sin nombre ({Clusters.Count + (_loose is null ? 0 : 1)})";

    /// <summary>Pregunta o título del grupo elegido.</summary>
    public string HeaderTitle => SelectedGroup?.Title ?? "Caras";

    /// <summary>Recuento de la cabecera: «34 caras».</summary>
    public string HeaderCount => SelectedGroup is { } group ? Caras(group.Count) : string.Empty;

    /// <summary>« · 3 seleccionadas» o, en Caras sueltas, « · elige las de una misma persona».</summary>
    public string HeaderSelectionSuffix
    {
        get
        {
            int selected = SelectedCount;
            if (selected > 0)
                return selected == 1 ? " · 1 seleccionada" : $" · {selected} seleccionadas";
            return IsLoose && HasFaces ? " · elige las de una misma persona" : string.Empty;
        }
    }

    /// <summary>Leyenda del parecido: con quién se compara en el grupo elegido.</summary>
    public string LegendText => SelectedGroup switch
    {
        { Kind: BoardGroupKind.Suggestion } group => $"% de parecido con {group.Title.Trim('¿', '?')}",
        { Kind: BoardGroupKind.Cluster } => "% de parecido con el resto del grupo",
        _ => string.Empty,
    };

    /// <summary>Alcance de la próxima acción: «las 34 caras del grupo» o «las 3 seleccionadas».</summary>
    public string ScopeText
    {
        get
        {
            if (SelectedCount > 0)
                return SelectedCount == 1 ? "1 cara seleccionada" : $"{SelectedCount} caras seleccionadas";
            if (SelectedGroup is { } group)
                return group.Count == 1 ? "la cara del grupo" : $"las {group.Count} caras del grupo";
            return string.Empty;
        }
    }

    /// <summary>«Sí, es Carlos Lema»; vacío fuera de las sugerencias.</summary>
    public string ConfirmText => SelectedGroup is { Kind: BoardGroupKind.Suggestion } group
        ? $"Sí, es {group.Title.Trim('¿', '?')}"
        : string.Empty;

    /// <summary>Hay algún grupo que mostrar.</summary>
    public bool HasGroups => Suggestions.Count + Clusters.Count + (_loose is null ? 0 : 1) > 0;

    /// <summary>El grupo elegido tiene caras.</summary>
    public bool HasFaces => _faces.Count > 0;

    /// <summary>Título del estado vacío: aún no se ha analizado o ya no quedan caras pendientes.</summary>
    public string EmptyTitle => _hasAnyFaces
        ? "Todas las caras tienen nombre. ¡Buen trabajo!"
        : "Argos aún no ha buscado caras en esta colección";

    /// <summary>Mensaje del estado vacío.</summary>
    public string EmptyMessage => _hasAnyFaces
        ? "Cuando añadas fotos nuevas, vuelve a analizar."
        : "El análisis se hace en segundo plano y puedes seguir usando Argos mientras tanto.";

    /// <summary>La vista debe abrir el visor con la foto y la cara resaltada.</summary>
    public event EventHandler<BoardFaceItem>? OpenPhotoRequested;

    /// <summary>Selecciona el grupo de sugerencias de una persona (al llegar desde Personas), si lo hay.</summary>
    public void SelectPerson(long personId)
    {
        foreach (BoardGroupItem group in Suggestions)
        {
            if (group.PersonId == personId)
            {
                SelectedGroup = group;
                return;
            }
        }
    }

    /// <summary>«Sí, es Carlos»: confirma las seleccionadas o todo el grupo si no hay selección.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private async Task ConfirmAsync()
    {
        if (_board is null)
            return;

        long[] ids = TargetFaceIds(wholeGroupFallback: true);
        if (ids.Length == 0)
            return;

        string message = string.Empty;
        bool ok = await TryWriteAsync(_ =>
        {
            _board.Confirm(ids);
            message = SelectedGroup is { Kind: BoardGroupKind.Suggestion, PersonId: long personId }
                ? $"{Caras(ids.Length)} asignadas a {NameOf(personId)}"
                : $"{Caras(ids.Length)} asignadas";
        }, "No puedo asignar las caras").ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync(message).ConfigureAwait(true);
    }

    /// <summary>
    /// Asigna las caras a una persona por su nombre: si ya existe se unen a ella; si no, se crea
    /// con ese nombre (tarea 112).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanCloseGroup))]
    private async Task AssignPersonAsync()
    {
        if (_board is null)
            return;

        long[] ids = TargetFaceIds(wholeGroupFallback: true);
        if (ids.Length == 0)
            return;

        IReadOnlyList<Person> people;
        try
        {
            people = await ReadDatabaseAsync(session => session.Db.Catalog.GetPeople()).ConfigureAwait(true)
                ?? Array.Empty<Person>();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo asignar las caras", ex.Message);
            return;
        }

        string? chosen = _services.Dialogs.Prompt("Asignar a persona", "Persona (elige una o escribe un nombre nuevo)", null,
            people.OrderBy(person => person.Name, StringComparer.CurrentCulture).Select(person => person.Name).ToList());
        if (string.IsNullOrWhiteSpace(chosen))
            return;

        string name = chosen.Trim();
        Person? person = FindPerson(people, name);
        bool ok = person is null
            ? await TryWriteAsync(_ => _board.Name(ids, name), "No puedo crear la persona").ConfigureAwait(true)
            : await TryWriteAsync(_ => _board.MergeIntoPerson(ids, person.Id), "No puedo asignar las caras").ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync(person is null
            ? $"Persona nueva: {name}, con {Caras(ids.Length)}"
            : $"{Caras(ids.Length)} asignadas a {person.Name}").ConfigureAwait(true);
    }

    /// <summary>Quita la sugerencia y el grupo de las caras seleccionadas (o de la cara del cursor).</summary>
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private async Task RemoveAsync(BoardFaceItem? cursor)
    {
        if (_board is null || IsLoose)
            return;

        long[] ids = TargetFaceIds(cursor);
        if (ids.Length == 0)
            return;

        bool ok = await TryWriteAsync(_ => _board.Reject(ids), "No puedo quitar las caras")
            .ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync(ids.Length == 1 ? "1 cara quitada del grupo" : $"{ids.Length} caras quitadas del grupo")
            .ConfigureAwait(true);
    }

    /// <summary>
    /// Ignora las caras seleccionadas (o la cara del cursor). En un grupo sin asignar y sin nada
    /// seleccionado ignora el grupo entero (tarea 113).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanIgnore))]
    private async Task IgnoreAsync(BoardFaceItem? cursor)
    {
        if (_board is null)
            return;

        bool wholeGroup = IsCluster && !HasSelection && cursor is null;
        long[] ids = TargetFaceIds(cursor, wholeGroupFallback: IsCluster);
        if (ids.Length == 0)
            return;

        bool ok = await TryWriteAsync(_ => _board.Ignore(ids), "No puedo ignorar las caras")
            .ConfigureAwait(true);
        if (!ok)
            return;

        string message = wholeGroup
            ? $"Grupo ignorado: {Caras(ids.Length)}"
            : ids.Length == 1 ? "1 cara ignorada" : $"{ids.Length} caras ignoradas";
        await FinishActionAsync(message).ConfigureAwait(true);
    }

    /// <summary>Ignora el grupo entero, haya o no selección (menú «Más»).</summary>
    [RelayCommand(CanExecute = nameof(CanIgnoreGroup))]
    private async Task IgnoreGroupAsync()
    {
        if (_board is null || IsLoose || _faces.Count == 0)
            return;

        long[] ids = AllFaceIds();
        bool ok = await TryWriteAsync(_ => _board.Ignore(ids), "No puedo ignorar las caras")
            .ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync($"Grupo ignorado: {Caras(ids.Length)}").ConfigureAwait(true);
    }

    /// <summary>Quita del grupo todas sus caras, haya o no selección: vuelven a sueltas (menú de la lista).</summary>
    [RelayCommand(CanExecute = nameof(CanIgnoreGroup))]
    private async Task RemoveGroupAsync()
    {
        if (_board is null || IsLoose || _faces.Count == 0)
            return;

        long[] ids = AllFaceIds();
        bool ok = await TryWriteAsync(_ => _board.Reject(ids), "No puedo quitar las caras")
            .ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync($"Grupo quitado: {Caras(ids.Length)} vuelven a sueltas").ConfigureAwait(true);
    }

    /// <summary>
    /// Abre un grupo de la lista con sus caras cargadas y sin selección, para que las acciones
    /// de grupo actúen sobre él entero (menú contextual de la lista de grupos, tarea 90).
    /// </summary>
    public async Task FocusWholeGroupAsync(BoardGroupItem group)
    {
        if (group is null)
            throw new ArgumentNullException(nameof(group));

        if (!ReferenceEquals(SelectedGroup, group))
            SelectedGroup = group;
        await _faceLoad.ConfigureAwait(true);
        foreach (BoardFaceItem item in _faces)
            item.IsSelected = false;
    }

    /// <summary>Saca las caras seleccionadas del grupo y las deja como grupo aparte.</summary>
    [RelayCommand(CanExecute = nameof(CanSculpt))]
    private async Task SeparateAsync(BoardFaceItem? cursor)
    {
        if (_board is null || IsLoose)
            return;

        long[] ids = TargetFaceIds(cursor);
        if (ids.Length == 0)
            return;

        bool ok = await TryWriteAsync(_ => _board.Separate(ids), "No puedo separar las caras")
            .ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync($"{Caras(ids.Length)} separadas en un grupo nuevo").ConfigureAwait(true);
    }

    /// <summary>Une las caras seleccionadas con otro grupo sin nombre.</summary>
    [RelayCommand(CanExecute = nameof(CanMerge))]
    private async Task MergeIntoGroupAsync()
    {
        if (_board is null)
            return;

        MergeTarget[] targets = BuildClusterTargets();
        if (targets.Length == 0)
        {
            _services.Dialogs.Toast("No hay ningún otro grupo sin nombre con el que unir.");
            return;
        }

        string? chosen = _services.Dialogs.Prompt("Unir con grupo", "Grupo",
            null, targets.Select(target => target.Label).ToList());
        if (string.IsNullOrWhiteSpace(chosen))
            return;

        MergeTarget? target = targets.FirstOrDefault(item => item.Label == chosen.Trim());
        if (target is null)
            return;

        long[] ids = TargetFaceIds();
        if (ids.Length == 0)
            return;

        long destination = target.Id;
        bool ok = await TryWriteAsync(_ => _board.MergeIntoCluster(ids, destination), "No puedo unir las caras")
            .ConfigureAwait(true);
        if (!ok)
            return;

        await FinishActionAsync($"{Caras(ids.Length)} unidas con {target.Title}").ConfigureAwait(true);
    }

    /// <summary>Confirma todas las sugerencias con parecido ≥ 60 %.</summary>
    [RelayCommand(CanExecute = nameof(CanConfirmAllAbove))]
    private async Task ConfirmAllAboveAsync()
    {
        if (_board is null)
            return;

        int people = 0;
        foreach (BoardGroupItem group in Suggestions)
        {
            if (_sourceByKey.TryGetValue(group.Key, out BoardGroup? source)
                && source.Faces.Any(face => face.Score is double score && score >= HighConfidence))
                people++;
        }

        int count = 0;
        bool ok = await TryWriteAsync(
            _ => count = _board.ConfirmAllAbove(HighConfidence, FolderScope),
            "No puedo asignar las caras").ConfigureAwait(true);
        if (!ok)
            return;

        if (count == 0)
        {
            _services.Dialogs.Toast("Ninguna sugerencia llega al 60 %");
            return;
        }

        await FinishActionAsync(people == 1
            ? $"{Caras(count)} asignadas a 1 persona"
            : $"{Caras(count)} asignadas a {people} personas").ConfigureAwait(true);
    }

    /// <summary>Abre la foto de una cara en el visor, con la cara resaltada si el visor lo permite.</summary>
    [RelayCommand]
    private void OpenPhoto(BoardFaceItem? item)
    {
        if (item is null)
            return;
        OpenPhotoRequested?.Invoke(this, item);
    }

    /// <summary>Deshace el último paso (el mismo que el deshacer global).</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task UndoAsync()
    {
        if (_services.Session is not { ReadOnly: false } session)
            return;
        if (!session.Db.Undo.CanUndo)
            return;

        bool ok = await TryWriteAsync(s => s.Db.Undo.Undo(), "No puedo deshacer").ConfigureAwait(true);
        if (!ok)
            return;

        await ReloadAsync().ConfigureAwait(true);
        _services.RaiseFacesChanged();
    }

    /// <summary>Rehace el último paso deshecho (el mismo que el rehacer global).</summary>
    [RelayCommand(CanExecute = nameof(CanEdit))]
    private async Task RedoAsync()
    {
        if (_services.Session is not { ReadOnly: false } session)
            return;
        if (!session.Db.Undo.CanRedo)
            return;

        bool ok = await TryWriteAsync(s => s.Db.Undo.Redo(), "No puedo rehacer").ConfigureAwait(true);
        if (!ok)
            return;

        await ReloadAsync().ConfigureAwait(true);
        _services.RaiseFacesChanged();
    }

    /// <summary>Vuelve a agrupar y a sugerir con las huellas actuales, en segundo plano.</summary>
    [RelayCommand(CanExecute = nameof(CanRecompute))]
    private async Task RecomputeAsync()
    {
        if (_services.Session is not { ReadOnly: false })
            return;

        string? modelId = null;
        bool read;
        try
        {
            read = await RunDatabaseAsync(s => modelId = s.Db.Catalog.GetFaceAnalysisModel()).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo reagrupar las caras", ex.Message);
            return;
        }

        // Se está cerrando la colección: no hay huellas que leer y tampoco que avisar.
        if (!read)
            return;

        if (modelId is null)
        {
            _services.Dialogs.Toast("Todavía no hay huellas de caras. Analiza primero.");
            return;
        }

        string? scope = FolderScope;
        bool regrouped;
        try
        {
            regrouped = await RunDatabaseAsync(s =>
            {
                FaceRefresh.Run(s, modelId, scope);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError("No puedo reagrupar las caras", ex.Message);
            return;
        }

        if (!regrouped)
            return;

        await ReloadAsync().ConfigureAwait(true);
        _services.RaiseFacesChanged();
    }

    /// <summary>Recarga la mesa conservando el grupo elegido; si desaparece, pasa al siguiente.</summary>
    public Task ReloadAsync() => ReloadAsync(keepShownOrder: false);

    /// <summary>
    /// Relee los grupos. Con <paramref name="keepShownOrder"/> (tras una acción) las caras que siguen
    /// en el mismo grupo conservan su posición en pantalla.
    /// </summary>
    private Task ReloadAsync(bool keepShownOrder) => BackgroundTask.GuardAsync(
        () => ReloadCoreAsync(keepShownOrder), _services,
        "No puedo mostrar las caras", "No he podido leer las caras de la colección");

    private async Task ReloadCoreAsync(bool keepShownOrder)
    {
        int generation = ++_reloadGeneration;

        if (_services.Session is not { } session)
        {
            Clear();
            SelectedGroup = null;
            PublishStatus();
            await _faceLoad.ConfigureAwait(true);
            return;
        }

        if (_board is null)
            _board = new FaceBoard(session);

        string? scope = FolderScope;
        string? previousKey = SelectedGroup?.Key;
        int previousIndex = 0;
        if (previousKey is not null)
        {
            IReadOnlyList<BoardGroupItem> current = OrderedGroups();
            for (int i = 0; i < current.Count; i++)
            {
                if (current[i].Key == previousKey)
                {
                    previousIndex = i;
                    break;
                }
            }
        }

        IReadOnlyList<BoardGroup> groups = await ReadDatabaseAsync(_ => _board.Load(scope)).ConfigureAwait(true)
            ?? new List<BoardGroup>();
        if (generation != _reloadGeneration)
            return;

        Dictionary<string, BitmapSource?> previews =
            await Task.Run(() => LoadPreviews(groups)).ConfigureAwait(true);
        if (generation != _reloadGeneration)
            return;

        _sourceByKey.Clear();
        var suggestions = new List<BoardGroupItem>();
        var clusters = new List<BoardGroupItem>();
        BoardGroupItem? loose = null;
        foreach (BoardGroup group in groups)
        {
            _sourceByKey[group.Key] = group;
            BitmapSource? preview = previews.TryGetValue(group.Key, out BitmapSource? value) ? value : null;
            var item = new BoardGroupItem(group, preview);
            switch (group.Kind)
            {
                case BoardGroupKind.Suggestion:
                    suggestions.Add(item);
                    break;
                case BoardGroupKind.Cluster:
                    clusters.Add(item);
                    break;
                default:
                    loose = item;
                    break;
            }
        }

        suggestions.Sort(static (left, right) => right.Count != left.Count
            ? right.Count.CompareTo(left.Count)
            : string.Compare(left.Title, right.Title, StringComparison.CurrentCulture));

        Replace(Suggestions, suggestions);
        Replace(Clusters, clusters);
        SetLoose(loose);
        OnPropertyChanged(nameof(SuggestionsHeader));
        OnPropertyChanged(nameof(ClustersHeader));
        OnPropertyChanged(nameof(HasSuggestions));
        OnPropertyChanged(nameof(HasGroups));

        bool hasAnyFaces = groups.Count == 0
            && await ReadDatabaseAsync(s => s.Db.Catalog.GetFaces(new FaceQuery()).Count > 0)
                .ConfigureAwait(true);
        if (generation != _reloadGeneration)
            return;

        _hasAnyFaces = hasAnyFaces;
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));

        IReadOnlyList<BoardGroupItem> ordered = OrderedGroups();
        BoardGroupItem? next = null;
        foreach (BoardGroupItem item in ordered)
        {
            if (previousKey is not null && item.Key == previousKey)
            {
                next = item;
                break;
            }
        }

        next ??= ordered.Count == 0 ? null : ordered[Math.Clamp(previousIndex, 0, ordered.Count - 1)];

        // Solo esta asignación conserva el orden: la vista también pone SelectedGroup a null al
        // vaciar las listas (enlace TwoWay) y esa carga no debe gastar la marca.
        _loadKeepsShownOrder = keepShownOrder;
        try
        {
            SelectedGroup = next;
        }
        finally
        {
            _loadKeepsShownOrder = false;
        }

        NotifyCommands();
        PublishStatus();
        await _faceLoad.ConfigureAwait(true);
    }

    /// <summary>Cambia el grupo elegido ±1 (RePág/AvPág).</summary>
    public void MoveGroupSelection(int delta)
    {
        IReadOnlyList<BoardGroupItem> ordered = OrderedGroups();
        if (ordered.Count == 0)
            return;

        int index = 0;
        if (SelectedGroup is { } current)
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                if (ReferenceEquals(ordered[i], current))
                {
                    index = i;
                    break;
                }
            }
        }

        SelectedGroup = ordered[Math.Clamp(index + delta, 0, ordered.Count - 1)];
    }

    /// <summary>Carga los recortes de las caras del rango visible, a petición de la rejilla.</summary>
    internal async void RequestCrops(int first, int last)
    {
        if (_faces.Count == 0)
            return;

        var pending = new List<BoardFaceItem>();
        int from = Math.Max(0, first);
        int to = Math.Min(last, _faces.Count - 1);
        for (int i = from; i <= to; i++)
        {
            BoardFaceItem item = _faces[i];
            if (item.Crop is null && !item.CropRequested)
            {
                item.CropRequested = true;
                pending.Add(item);
            }
        }

        if (pending.Count == 0)
            return;

        ThumbnailLoader? thumbs = TryThumbs();
        if (thumbs is null)
            return;

        int generation = _facesGeneration;
        try
        {
            Dictionary<long, BitmapSource?> loaded = await Task.Run(() =>
            {
                var result = new Dictionary<long, BitmapSource?>(pending.Count);
                foreach (BoardFaceItem item in pending)
                    result[item.FaceId] = thumbs.GetFaceCrop(item.FaceId);
                return result;
            }).ConfigureAwait(true);

            if (generation != _facesGeneration)
                return;

            foreach (BoardFaceItem item in pending)
            {
                if (loaded.TryGetValue(item.FaceId, out BitmapSource? crop))
                    item.Crop = crop;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo cargar los recortes de las caras: {ex.Message}");
        }
    }

    partial void OnSelectedGroupChanged(BoardGroupItem? value)
    {
        OnPropertyChanged(nameof(HeaderTitle));
        OnPropertyChanged(nameof(HeaderCount));
        OnPropertyChanged(nameof(HeaderSelectionSuffix));
        OnPropertyChanged(nameof(LegendText));
        OnPropertyChanged(nameof(ScopeText));
        OnPropertyChanged(nameof(ConfirmText));
        OnPropertyChanged(nameof(IsSuggestion));
        OnPropertyChanged(nameof(IsCluster));
        OnPropertyChanged(nameof(IsLoose));
        _faceLoad = LoadFacesAsync(value);
    }

    partial void OnFolderScopeChanged(string? value) => _ = ReloadAsync();

    partial void OnCropSizeChanged(double value)
    {
        if (value < MinCropSize)
            CropSize = MinCropSize;
        else if (value > MaxCropSize)
            CropSize = MaxCropSize;
    }

    private async Task FinishActionAsync(string message)
    {
        await ReloadAsync(keepShownOrder: true).ConfigureAwait(true);
        _services.RaiseFacesChanged();
        _services.Dialogs.Toast(message, "Deshacer", () => UndoCommand.Execute(null));
    }

    private async Task LoadFacesAsync(BoardGroupItem? group)
    {
        int generation = ++_facesGeneration;
        bool keepOrder = _loadKeepsShownOrder;
        string? previousKey = _shownKey;
        long[] previousIds = _shownFaceIds;
        // El orden mostrado se recuerda aunque llegue una carga sin grupo (la vista pone null al
        // vaciar las listas): solo lo sustituye la siguiente carga de un grupo.
        ClearFaces();
        OnPropertyChanged(nameof(HeaderSelectionSuffix));

        if (group is null || !_sourceByKey.TryGetValue(group.Key, out BoardGroup? source))
            return;

        string? subject = group.Kind switch
        {
            BoardGroupKind.Suggestion => source.Title,
            BoardGroupKind.Cluster => "el resto del grupo",
            _ => null,
        };

        var items = new List<BoardFaceItem>(source.Faces.Count);
        foreach (BoardFace face in source.Faces)
            items.Add(new BoardFaceItem(face.FaceId, face.PhotoId, face.Score, subject));

        List<BoardFaceItem> ordered;
        if (keepOrder && group.Key == previousKey)
        {
            // Tras una acción sobre la misma mesa, las caras que siguen conservan su posición y
            // las nuevas van al final, en el orden de origen de FaceBoard.Load.
            var rank = new Dictionary<long, int>(previousIds.Length);
            for (int index = 0; index < previousIds.Length; index++)
                rank[previousIds[index]] = index;
            ordered = items
                .OrderBy(face => rank.TryGetValue(face.FaceId, out int index) ? index : int.MaxValue)
                .ToList();
        }
        else
        {
            // OrderByDescending es estable: conserva el orden de origen de FaceBoard.Load en los
            // empates (por FaceId en sueltas; por centroide o puntuación en grupos).
            ordered = items
                .OrderByDescending(static face => face.Score ?? double.NegativeInfinity)
                .ToList();
        }

        if (generation != _facesGeneration)
            return;

        foreach (BoardFaceItem item in ordered)
        {
            item.PropertyChanged += OnFacePropertyChanged;
            _faces.Add(item);
        }

        _shownKey = group.Key;
        _shownFaceIds = ordered.Select(static face => face.FaceId).ToArray();

        OnPropertyChanged(nameof(Faces));
        OnPropertyChanged(nameof(HeaderSelectionSuffix));
        OnPropertyChanged(nameof(HasFaces));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectedCount));
        NotifyCommands();
    }

    private Dictionary<string, BitmapSource?> LoadPreviews(IReadOnlyList<BoardGroup> groups)
    {
        var previews = new Dictionary<string, BitmapSource?>(groups.Count, StringComparer.Ordinal);
        ThumbnailLoader? thumbs = TryThumbs();
        foreach (BoardGroup group in groups)
        {
            BitmapSource? preview = null;
            if (thumbs is not null && group.Faces.Count > 0)
                preview = thumbs.GetFaceCrop(group.Faces[0].FaceId);
            previews[group.Key] = preview;
        }
        return previews;
    }

    private void OnFacePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardFaceItem.IsSelected))
        {
            OnPropertyChanged(nameof(HeaderSelectionSuffix));
            OnPropertyChanged(nameof(ScopeText));
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedCount));
            NotifyCommands();
        }
    }

    /// <summary>
    /// Caras a las que se aplica una acción: la selección; si no hay, la cara del cursor cuando se
    /// pide desde el teclado; y solo al cerrar, todo el grupo (docs/diseno-grafico/tarea-64-caras.md §3.3).
    /// </summary>
    private long[] TargetFaceIds(BoardFaceItem? cursor = null, bool wholeGroupFallback = false)
    {
        var selected = new List<long>();
        foreach (BoardFaceItem item in _faces)
        {
            if (item.IsSelected)
                selected.Add(item.FaceId);
        }

        if (selected.Count > 0)
            return selected.ToArray();
        if (cursor is not null)
            return new[] { cursor.FaceId };
        return wholeGroupFallback ? AllFaceIds() : Array.Empty<long>();
    }

    private long[] AllFaceIds()
    {
        var all = new long[_faces.Count];
        for (int i = 0; i < _faces.Count; i++)
            all[i] = _faces[i].FaceId;
        return all;
    }

    /// <summary>Destinos posibles de «Unir con grupo»: los demás grupos sin nombre.</summary>
    private MergeTarget[] BuildClusterTargets()
    {
        var targets = new List<MergeTarget>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        string? currentKey = SelectedGroup is { Kind: BoardGroupKind.Cluster } group ? group.Key : null;

        foreach (BoardGroupItem cluster in Clusters)
        {
            if (cluster.Key == currentKey)
                continue;
            int separator = cluster.Key.IndexOf(':');
            if (separator <= 0 || !long.TryParse(cluster.Key[(separator + 1)..], out long clusterId))
                continue;

            string label = $"{cluster.Title} · {Caras(cluster.Count)}";
            if (seen.TryGetValue(label, out int count))
            {
                seen[label] = count + 1;
                label = $"{label} ({count + 1})";
            }
            else
            {
                seen[label] = 1;
            }
            targets.Add(new MergeTarget(label, cluster.Title, clusterId));
        }

        return targets.ToArray();
    }

    private IReadOnlyList<BoardGroupItem> OrderedGroups()
    {
        var list = new List<BoardGroupItem>(Suggestions.Count + Clusters.Count + 1);
        list.AddRange(Suggestions);
        list.AddRange(Clusters);
        if (_loose is not null)
            list.Add(_loose);
        return list;
    }

    private void SetLoose(BoardGroupItem? value)
    {
        _loose = value;
        LooseItems.Clear();
        if (value is not null)
            LooseItems.Add(value);
        OnPropertyChanged(nameof(Loose));
        OnPropertyChanged(nameof(HasUnnamedGroups));
    }

    private void Clear()
    {
        Suggestions.Clear();
        Clusters.Clear();
        SetLoose(null);
        OnPropertyChanged(nameof(HasSuggestions));
        _sourceByKey.Clear();
        ClearFaces();
        OnPropertyChanged(nameof(HeaderSelectionSuffix));
    }

    private void ClearFaces()
    {
        foreach (BoardFaceItem item in _faces)
            item.PropertyChanged -= OnFacePropertyChanged;
        _faces.Clear();
        OnPropertyChanged(nameof(Faces));
        OnPropertyChanged(nameof(HasSelection));
    }

    private static void Replace(ObservableCollection<BoardGroupItem> target, List<BoardGroupItem> items)
    {
        target.Clear();
        foreach (BoardGroupItem item in items)
            target.Add(item);
    }

    private void NotifyCommands()
    {
        ConfirmCommand.NotifyCanExecuteChanged();
        AssignPersonCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        IgnoreCommand.NotifyCanExecuteChanged();
        IgnoreGroupCommand.NotifyCanExecuteChanged();
        ConfirmAllAboveCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        RecomputeCommand.NotifyCanExecuteChanged();
        SeparateCommand.NotifyCanExecuteChanged();
        MergeIntoGroupCommand.NotifyCanExecuteChanged();
    }

    private async Task<bool> TryWriteAsync(Action<CollectionSession> action, string title)
    {
        try
        {
            return await RunDatabaseAsync(action).ConfigureAwait(true);
        }
        catch (ReadOnlyCatalogException)
        {
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _services.Dialogs.ShowError(title, ex.Message);
            return false;
        }
    }

    private Task<bool> RunDatabaseAsync(Action<CollectionSession> action)
    {
        if (Application.Current is null)
            return Task.FromResult(_services.TryWithDatabase(action));

        return Task.Run(() => _services.TryWithDatabase(action));
    }

    private Task<T?> ReadDatabaseAsync<T>(Func<CollectionSession, T> func)
    {
        if (Application.Current is null)
            return Task.FromResult(_services.TryWithDatabase(func));

        return Task.Run(() => _services.TryWithDatabase(func));
    }

    private ThumbnailLoader? TryThumbs()
    {
        try
        {
            return _services.Thumbs;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>«Sí, es …» solo existe en las sugerencias.</summary>
    private bool CanConfirm() => CanEdit && HasFaces && IsSuggestion;

    /// <summary>Cerrar el grupo: en Caras sueltas exige selección.</summary>
    private bool CanCloseGroup() => CanEdit && HasFaces && (!IsLoose || HasSelection);

    private bool CanRemove() => CanEdit && HasFaces && HasSelection && !IsLoose;

    /// <summary>Ignorar: con selección, o sin ella en un grupo sin asignar (tarea 113).</summary>
    private bool CanIgnore() => CanEdit && HasFaces && (HasSelection || IsCluster);

    private bool CanIgnoreGroup() => CanEdit && HasFaces && !IsLoose;

    private bool CanSculpt() => CanEdit && HasFaces && HasSelection && !IsLoose;

    private bool CanMerge() => CanEdit && HasFaces && HasSelection && (IsCluster || IsLoose);

    private bool CanConfirmAllAbove() => CanEdit && Suggestions.Count > 0;

    private bool CanRecompute() => CanEdit;

    /// <summary>Publica en la barra de estado cuántas caras quedan sin nombre.</summary>
    private void PublishStatus()
    {
        int unnamed = 0;
        foreach (BoardGroupItem group in Suggestions)
            unnamed += group.Count;
        foreach (BoardGroupItem group in Clusters)
            unnamed += group.Count;
        if (_loose is not null)
            unnamed += _loose.Count;

        _services.SetScreenStatus(unnamed switch
        {
            0 => null,
            1 => "1 cara sin nombre",
            _ => $"{unnamed} caras sin nombre",
        });
    }

    private string NameOf(long personId) =>
        _services.TryWithDatabase(session => session.Db.Catalog.GetPerson(personId)?.Name)
        ?? personId.ToString(CultureInfo.InvariantCulture);

    private static string Caras(int count) => count == 1 ? "1 cara" : $"{count} caras";

    /// <summary>Busca una persona sin distinguir mayúsculas ni tildes.</summary>
    private static Person? FindPerson(IReadOnlyList<Person> people, string name)
    {
        string wanted = NormalizeName(name);
        return people.FirstOrDefault(person => NormalizeName(person.Name) == wanted);
    }

    private static string NormalizeName(string name)
    {
        string decomposed = name.Trim().Normalize(NormalizationForm.FormD);
        var builder = new System.Text.StringBuilder(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToUpperInvariant(character));
        }
        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Destino de «Unir con grupo»: otro grupo sin nombre.</summary>
    private sealed record MergeTarget(string Label, string Title, long Id);
}
