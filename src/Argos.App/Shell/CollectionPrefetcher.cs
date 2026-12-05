using System.Diagnostics;
using System.IO;
using Argos.App.Browser;
using Argos.App.Common;
using Argos.Core.Collections;
using Argos.Core.Queries;

namespace Argos.App.Shell;

/// <summary>Colección abierta de forma especulativa, con el cargador de miniaturas de esa sesión.</summary>
internal sealed record PrefetchedCollection(CollectionSession Session, ThumbnailLoader Thumbs);

/// <summary>
/// Abre la colección probable en segundo plano mientras el usuario mira la pantalla inicial, para
/// pagar la comprobación de integridad en frío (lenta por red) antes de que haga falta, y precarga
/// en memoria lo que se verá primero. Si el usuario abre otra colección, libera lo especulado.
/// </summary>
internal sealed class CollectionPrefetcher : IDisposable
{
    private readonly Func<string, CollectionSession> _open;
    private readonly LocalCache _cache;
    private readonly object _sync = new();
    private string? _path;
    private bool _started;
    private Task<PrefetchedCollection?>? _opening;
    private Task? _release;

    /// <summary>Crea el precargador con la función que abre la sesión y la caché local de la máquina.</summary>
    public CollectionPrefetcher(Func<string, CollectionSession> open, LocalCache cache)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
    }

    /// <summary>Empieza a abrir la colección, sin bloquear. Solo vale la primera llamada.</summary>
    public void Start(string collectionPath)
    {
        if (collectionPath is null)
            throw new ArgumentNullException(nameof(collectionPath));

        lock (_sync)
        {
            if (_started)
                return;

            _started = true;
            _path = collectionPath;
            _opening = Task.Run(() => OpenAndPreload(collectionPath));
        }
    }

    /// <summary>Indica si esta apertura por adelantado corresponde a la ruta indicada.</summary>
    public bool IsForPath(string collectionPath) =>
        collectionPath is not null && _path is not null && SamePath(_path, collectionPath);

    /// <summary>
    /// Entrega la colección abierta si es la de esa ruta (sin distinguir mayúsculas) y se abrió; si no,
    /// devuelve null. Con otra ruta espera a que se libere lo especulado antes de devolver, para que
    /// nunca haya dos sesiones de la misma ruta vivas. Solo se puede tomar una vez.
    /// </summary>
    public async Task<PrefetchedCollection?> TakeAsync(string collectionPath)
    {
        if (collectionPath is null)
            throw new ArgumentNullException(nameof(collectionPath));

        Task<PrefetchedCollection?>? opening;
        lock (_sync)
        {
            if (_opening is null)
                return null;

            if (!SamePath(_path!, collectionPath))
            {
                opening = null;
            }
            else
            {
                opening = _opening;
                _opening = null;
            }
        }

        if (opening is null)
        {
            await ReleaseAsync().ConfigureAwait(false);
            return null;
        }

        return await opening.ConfigureAwait(false);
    }

    /// <summary>
    /// Libera en segundo plano la sesión no adoptada y devuelve la tarea que la espera; sin nada que
    /// liberar, ya está completada. Se puede llamar varias veces.
    /// </summary>
    internal Task ReleaseAsync()
    {
        lock (_sync)
        {
            if (_release is not null)
                return _release;

            Task<PrefetchedCollection?>? opening = _opening;
            _opening = null;
            _release = opening is null ? Task.CompletedTask : Task.Run(() => ReleaseWhenOpened(opening));
            return _release;
        }
    }

    /// <summary>Libera la sesión no adoptada en segundo plano, sin esperar a que termine.</summary>
    public void Dispose() => _ = ReleaseAsync();

    /// <summary>Caras de portada y encuadres de todas las personas, en el orden de la rejilla.</summary>
    internal static IReadOnlyList<ThumbnailLoader.PortraitRef> ReadCovers(CollectionSession session) =>
        new PeopleStats(session.Db).All()
            .Where(static person => person.CoverFaceId is not null)
            .Select(static person => new ThumbnailLoader.PortraitRef(person.CoverFaceId!.Value,
                person.CoverFaceId is not null ? person.CoverCrop : null))
            .ToArray();

    private PrefetchedCollection? OpenAndPreload(string collectionPath)
    {
        CollectionSession session;
        try
        {
            session = _open(collectionPath);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo abrir por adelantado '{collectionPath}': {ex.Message}");
            return null;
        }

        ThumbnailLoader thumbs;
        try
        {
            thumbs = new ThumbnailLoader(session);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo crear las miniaturas de '{collectionPath}': {ex.Message}");
            session.Dispose();
            return null;
        }

        _ = thumbs.RunInBackground(ct => Preload(session, thumbs, collectionPath, ct));
        return new PrefetchedCollection(session, thumbs);
    }

    /// <summary>Miniaturas de la pantalla de llegada primero y luego los retratos de las personas.</summary>
    private void Preload(CollectionSession session, ThumbnailLoader thumbs, string collectionPath,
        CancellationToken ct)
    {
        LandingSnapshot? landing = _cache.ReadLanding(collectionPath);
        if (landing is not null)
        {
            var ids = new List<long>(landing.GridPhotoIds.Count + 1);
            if (landing.PreviewPhotoId is long preview)
                ids.Add(preview);
            ids.AddRange(landing.GridPhotoIds);
            thumbs.PrefetchThumbnails(ids, ct);
        }

        IReadOnlyList<ThumbnailLoader.PortraitRef> covers;
        lock (BrowserDatabase.Lock)
            covers = ReadCovers(session);
        thumbs.PrefetchFaceCrops(covers.Select(static cover => cover.FaceId).ToArray(), ct);
        thumbs.PrefetchPortraits(covers, ct);
    }

    private static async Task ReleaseWhenOpened(Task<PrefetchedCollection?> opening)
    {
        PrefetchedCollection? opened = await opening.ConfigureAwait(false);
        if (opened is not null)
            Release(opened);
    }

    /// <summary>Libera una colección especulada que no se adopta; el llamador decide en qué hilo.</summary>
    internal static void Release(PrefetchedCollection opened)
    {
        try
        {
            opened.Thumbs.Dispose();
            // Sin tope: la precarga puede estar leyendo la sesión, que no se libera hasta que termine.
            opened.Thumbs.WaitForExit(Timeout.InfiniteTimeSpan);
            opened.Session.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo liberar la colección abierta por adelantado: {ex.Message}");
        }
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(Normalize(left), Normalize(right), StringComparison.OrdinalIgnoreCase);

    private static string Normalize(string path) =>
        Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
