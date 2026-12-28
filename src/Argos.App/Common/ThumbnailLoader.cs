using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Argos.App.Browser;
using Argos.Core.Collections;
using Argos.Core.Imaging;
using Argos.Core.Model;

namespace Argos.App.Shell;

/// <summary>
/// Carga miniaturas y recortes de cara en segundo plano: cola LIFO con prioridad a lo visible,
/// cuatro hilos y una caché en memoria LRU de bitmaps congelados (por defecto
/// <see cref="DefaultCacheCapacity"/>). Las lecturas de la base se serializan (la conexión de
/// SQLite no es segura entre hilos) y las miniaturas de una tanda visible se leen y decodifican
/// por lotes para evitar una ida y vuelta por foto.
/// </summary>
public sealed class ThumbnailLoader : IDisposable
{
    private const int WorkerCount = 4;
    private const int FaceCropLongSide = 192;

    /// <summary>Lado mayor del retrato de Personas a 96 ppp: 144 × 192 (3:4).</summary>
    private const int PortraitLongSide = 192;

    /// <summary>Hilos que usan la pregeneración en segundo plano (menos que la carga visible).</summary>
    private const int PregenerateWorkerCount = 2;

    /// <summary>Fotos por lote en la pregeneración: acota la memoria y agrupa las escrituras.</summary>
    private const int PregenerateBatchSize = 128;

    /// <summary>Capacidad de la caché LRU en memoria: 2.000 bitmaps congelados.</summary>
    public const int DefaultCacheCapacity = 2000;

    /// <summary>Capacidad de la caché LRU de recortes de cara: 4.000 retratos congelados.</summary>
    public const int DefaultFaceCropCapacity = 4000;

    /// <summary>Elementos por tanda en la precarga: acota el tiempo que se retiene el cerrojo de la base.</summary>
    private const int PrefetchBatchSize = 50;

    private readonly CollectionSession _session;
    private readonly Dispatcher? _dispatcher;
    private readonly object _sync = new();
    private readonly object _dbSync = new();
    private readonly Stack<long> _queue = new();
    private readonly Dictionary<long, List<ThumbnailRequest>> _pending = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private readonly LruCache _cache;
    private readonly LruCache _faceCache = new(DefaultFaceCropCapacity);
    private readonly LruCache _portraitCache = new(DefaultFaceCropCapacity);
    private readonly Task[] _workers;
    private Task _pregenerate = Task.CompletedTask;
    private Task _prefetch = Task.CompletedTask;
    private double _pixelsPerDip = DetectPixelsPerDip();

    private bool _disposed;

    /// <summary>
    /// Píxeles físicos por DIP del monitor donde se muestran los retratos. A 1 se genera 144 × 192;
    /// a 2, 288 × 384 con 192 ppp, que se ven nítidos al mismo tamaño lógico. Cambiarlo vacía la
    /// caché de retratos, que se generan a la escala nueva.
    /// </summary>
    public double PixelsPerDip
    {
        get => _pixelsPerDip;
        set
        {
            if (!(value > 0) || !double.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), "La escala de píxeles por DIP debe ser positiva.");
            if (Math.Abs(_pixelsPerDip - value) < 0.001)
                return;

            _pixelsPerDip = value;
            _portraitCache.Clear();
        }
    }

    /// <summary>Crea el cargador para una colección abierta con la caché por defecto.</summary>
    public ThumbnailLoader(CollectionSession session) : this(session, DefaultCacheCapacity)
    {
    }

    /// <summary>
    /// Crea el cargador con una capacidad de caché LRU concreta (número de bitmaps congelados).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="cacheCapacity"/> es menor que 1.</exception>
    public ThumbnailLoader(CollectionSession session, int cacheCapacity)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        if (cacheCapacity < 1)
            throw new ArgumentOutOfRangeException(nameof(cacheCapacity), cacheCapacity,
                "La caché de miniaturas debe guardar al menos un bitmap.");
        _cache = new LruCache(cacheCapacity);
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        _workers = new Task[WorkerCount];
        for (int i = 0; i < WorkerCount; i++)
            _workers[i] = Task.Run(WorkerLoop);
    }

    /// <summary>Miniatura ya en caché, o null si aún no se ha cargado.</summary>
    public BitmapSource? TryGetCached(long photoId) => _cache.TryGet(photoId);

    /// <summary>Recorte de cara ya en la caché de memoria, o null si aún no se ha cargado.</summary>
    public BitmapSource? TryGetCachedFaceCrop(long faceId) => _faceCache.TryGet(faceId);

    /// <summary>
    /// Retrato ya en memoria para una cara y su encuadre guardado, o null si aún no se ha cargado.
    /// Sin encuadre devuelve el recorte de la cara, como antes.
    /// </summary>
    public BitmapSource? TryGetCachedPortrait(long faceId, CoverCrop? crop) =>
        crop is { IsValid: true } saved
            ? _portraitCache.TryGet(PortraitKey(faceId, saved))
            : _faceCache.TryGet(faceId);

    /// <summary>
    /// Pide la miniatura de una foto; <paramref name="onReady"/> se llama en el hilo de interfaz.
    /// Devuelve la petición concreta para poder cancelarla sin afectar a las demás peticiones de
    /// la misma foto (varias celdas pueden mostrar la misma portada).
    /// </summary>
    /// <param name="onError">Si se indica, recibe el motivo cuando la miniatura no se puede generar.</param>
    public ThumbnailRequest Request(long photoId, Action<BitmapSource> onReady, Action<string>? onError = null)
    {
        if (onReady is null)
            throw new ArgumentNullException(nameof(onReady));

        var request = new ThumbnailRequest(photoId, onReady, onError);
        BitmapSource? cached = _cache.TryGet(photoId);
        if (cached is not null)
        {
            Post(() => onReady(cached));
            return request;
        }

        bool first;
        lock (_sync)
        {
            first = !_pending.TryGetValue(photoId, out List<ThumbnailRequest>? waiting);
            if (first)
            {
                waiting = new List<ThumbnailRequest>();
                _pending[photoId] = waiting;
                _queue.Push(photoId);
            }

            waiting!.Add(request);
        }

        if (first)
            _signal.Release();

        return request;
    }

    /// <summary>
    /// Cancela una petición concreta (celda reciclada). Si ya se sirvió, no hace nada. La carga de
    /// la foto solo se abandona cuando no le quedan peticiones pendientes.
    /// </summary>
    public void Cancel(ThumbnailRequest request)
    {
        if (request is null)
            throw new ArgumentNullException(nameof(request));

        lock (_sync)
        {
            if (!_pending.TryGetValue(request.PhotoId, out List<ThumbnailRequest>? waiting))
                return;
            waiting.Remove(request);
            if (waiting.Count == 0)
                _pending.Remove(request.PhotoId);
        }
    }

    /// <summary>
    /// Pide en lote las miniaturas de una tanda (las celdas visibles): lee metadatos y `thumbs.db`
    /// en sendas consultas, decodifica en paralelo fuera del hilo de interfaz y entrega todas las
    /// que ha podido en una única llamada en el hilo de interfaz. Las que ya están en la caché se
    /// devuelven sin tocar el disco.
    /// </summary>
    /// <param name="onReady">Recibe los bitmaps que se han podido cargar, en el orden pedido.</param>
    /// <param name="onError">Si se indica, recibe el motivo cuando no se ha podido cargar ninguna.</param>
    public void RequestMany(IReadOnlyList<long> photoIds, Action<IReadOnlyList<BitmapSource>> onReady,
        Action<string>? onError = null)
    {
        if (photoIds is null)
            throw new ArgumentNullException(nameof(photoIds));
        if (onReady is null)
            throw new ArgumentNullException(nameof(onReady));
        if (_disposed)
            return;

        long[] ids = photoIds.Where(static id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
        {
            Post(() => onReady(Array.Empty<BitmapSource>()));
            return;
        }

        _ = Task.Run(() =>
        {
            List<BitmapSource> bitmaps;
            string? error;
            try
            {
                (bitmaps, error) = LoadBatch(ids);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo cargar el lote de miniaturas: {ex.Message}");
                Post(() => onError?.Invoke("No se pueden mostrar estas fotos."));
                return;
            }

            Post(() =>
            {
                if (bitmaps.Count > 0)
                    onReady(bitmaps);
                else
                    onError?.Invoke(error ?? "No se pueden mostrar estas fotos.");
            });
        });
    }

    /// <summary>
    /// Pregenera las miniaturas de todas las fotos presentes de la colección. La lista de fotos se
    /// lee de una vez, bajo el mismo cerrojo que la base; el resto de la generación no vuelve a
    /// tocar `argos.db` (solo `thumbs.db`), para no competir con la interfaz mientras se escribe.
    /// </summary>
    public Task PregenerateAsync()
    {
        if (_disposed || _session.ReadOnly)
            return Task.CompletedTask;

        PregenerateItem[] items;
        lock (BrowserDatabase.Lock)
        lock (_dbSync)
            items = _session.Db.Catalog.GetPhotos()
                .Where(static photo => !photo.Missing)
                .Select(ToPregenerateItem)
                .ToArray();
        return SchedulePregenerate(items);
    }

    /// <summary>
    /// Genera en segundo plano, sin prisa y sin callbacks, las miniaturas que falten de las fotos
    /// indicadas, escribiéndolas por lotes. Tras un escaneo calienta `thumbs.db` para que abrir una
    /// carpeta sea instantáneo. La tarea se puede esperar en las pruebas.
    /// </summary>
    public Task PregenerateAsync(IReadOnlyList<long> photoIds)
    {
        if (photoIds is null)
            throw new ArgumentNullException(nameof(photoIds));

        long[] ids = photoIds.Where(static id => id > 0).Distinct().ToArray();
        if (ids.Length == 0 || _disposed || _session.ReadOnly)
            return Task.CompletedTask;

        PregenerateItem[] items;
        lock (BrowserDatabase.Lock)
        lock (_dbSync)
            items = _session.Db.Catalog.GetPhotosByIds(ids).Values
                .Where(static photo => !photo.Missing)
                .Select(ToPregenerateItem)
                .ToArray();
        return SchedulePregenerate(items);
    }

    private PregenerateItem ToPregenerateItem(Photo photo) =>
        new(photo.Id, photo.MtimeUtc, RelPath.ToAbsolute(_session.RootPath, photo.RelPath));

    private Task SchedulePregenerate(PregenerateItem[] items)
    {
        if (items.Length == 0)
            return Task.CompletedTask;

        // El token se captura al programar: al ejecutarse la continuación, Dispose pudo ya
        // liberar el CancellationTokenSource y leer .Token daría ObjectDisposedException.
        CancellationToken token = _cts.Token;
        lock (_sync)
        {
            _pregenerate = _pregenerate.ContinueWith(
                _ => PregenerateCore(items, token), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            return _pregenerate;
        }
    }

    /// <summary>Recorte de cara de `faces.db`; si no existe, lo recorta de la foto y lo guarda.</summary>
    public BitmapSource? GetFaceCrop(long faceId)
    {
        BitmapSource? cached = _faceCache.TryGet(faceId);
        if (cached is not null)
            return cached;

        byte[]? crop;
        Face? face;
        Photo? photo;
        string? path = null;

        lock (BrowserDatabase.Lock)
        lock (_dbSync)
        {
            crop = _session.FaceCrops.Get(faceId);
            face = crop is null ? _session.Db.Catalog.GetFace(faceId) : null;
            photo = face is null ? null : _session.Db.Catalog.GetPhoto(face.PhotoId);
            if (photo is not null)
                path = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
        }

        if (crop is not null)
            return CacheFaceCrop(faceId, crop);
        if (face is null || photo is null || path is null || !File.Exists(path))
            return null;

        try
        {
            BitmapSource full = ImageLoader.Load(path, LongSideForCrop(photo));
            BitmapSource cropped = CropFace(full, face.Rect);
            byte[] jpeg = EncodeJpeg(cropped, FaceCropLongSide);
            if (!_session.ReadOnly)
            {
                lock (_dbSync)
                    _session.FaceCrops.Put(faceId, jpeg);
            }
            // Se guarda el recorte ya reducido, no el CroppedBitmap: este retendría la foto entera.
            return CacheFaceCrop(faceId, jpeg);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo recortar la cara {faceId}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Retrato de una persona: con encuadre guardado se recorta la foto entera a ese rectángulo
    /// (coordenadas relativas a la foto ya orientada); sin encuadre, el recorte de la cara de siempre.
    /// </summary>
    public BitmapSource? GetPortrait(long faceId, CoverCrop? crop)
    {
        if (crop is not { IsValid: true } saved)
            return GetFaceCrop(faceId);

        long key = PortraitKey(faceId, saved);
        BitmapSource? cached = _portraitCache.TryGet(key);
        if (cached is not null)
            return cached;

        // El retrato recortado se guarda en faces.db con una clave negativa propia (no choca con
        // los ids de cara) y se distingue por escala: en otro DPI se regenera.
        long diskKey = PortraitDiskKey(faceId, saved, _pixelsPerDip);
        byte[]? stored;
        lock (BrowserDatabase.Lock)
        lock (_dbSync)
            stored = _session.FaceCrops.Get(diskKey);
        if (stored is not null)
            return CachePortrait(key, stored);

        Face? face;
        Photo? photo;
        string? path = null;
        lock (BrowserDatabase.Lock)
        lock (_dbSync)
        {
            face = _session.Db.Catalog.GetFace(faceId);
            photo = face is null ? null : _session.Db.Catalog.GetPhoto(face.PhotoId);
            if (photo is not null)
                path = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
        }

        if (face is null || photo is null || path is null || !File.Exists(path))
            return null;

        try
        {
            int maxLongSide = DecodeLongSideForPortrait(photo.Width, photo.Height, saved, _pixelsPerDip);
            BitmapSource full = ImageLoader.Load(path, maxLongSide);
            BitmapSource cropped = CollectionCover.CropPhoto(full, saved);
            byte[] jpeg = EncodePortrait(cropped, _pixelsPerDip);
            if (!_session.ReadOnly)
            {
                lock (BrowserDatabase.Lock)
                lock (_dbSync)
                    _session.FaceCrops.Put(diskKey, jpeg);
            }
            return CachePortrait(key, jpeg);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo recortar el retrato de la cara {faceId}: {ex.Message}");
            return null;
        }
    }

    private static long PortraitKey(long faceId, CoverCrop crop) =>
        ((long)(uint)HashCode.Combine(crop.X, crop.Y, crop.Width, crop.Height) << 32) | (uint)faceId;

    /// <summary>
    /// Clave con el bit alto encendido para guardar el retrato en la tabla de recortes de faces.db
    /// sin chocar con los ids de cara (positivos). Incluye la escala para no reutilizar un retrato
    /// generado a otro DPI.
    /// </summary>
    private static long PortraitDiskKey(long faceId, CoverCrop crop, double pixelsPerDip)
    {
        int dpiBucket = (int)Math.Round(pixelsPerDip * 100);
        long key = ((long)(uint)HashCode.Combine(crop.X, crop.Y, crop.Width, crop.Height, dpiBucket) << 32) |
            (uint)faceId;
        return key | long.MinValue;
    }

    private BitmapSource CachePortrait(long key, byte[] jpeg)
    {
        BitmapSource bitmap = Decode(jpeg);
        _portraitCache.Set(key, bitmap);
        return bitmap;
    }

    /// <summary>
    /// Carga en la caché de memoria los recortes de cara ya guardados en `faces.db`, en tandas
    /// pequeñas para no retener el cerrojo. No recorta ninguno que falte. Se cancela con
    /// <paramref name="ct"/> o al cerrar el cargador; un fallo se traza.
    /// </summary>
    public Task PrefetchFaceCropsAsync(IReadOnlyList<long> faceIds, CancellationToken ct)
    {
        if (faceIds is null)
            throw new ArgumentNullException(nameof(faceIds));

        return RunInBackground(token => PrefetchFaceCrops(faceIds, token), ct);
    }

    /// <summary>Cara de portada y encuadre de una persona, para precargar su retrato.</summary>
    internal readonly record struct PortraitRef(long FaceId, CoverCrop? Crop);

    /// <summary>
    /// Carga en memoria los retratos con encuadre ya guardados en faces.db. No recorta ninguno que
    /// falte; los que no tienen encuadre los cubre <see cref="PrefetchFaceCropsAsync"/>.
    /// </summary>
    internal Task PrefetchPortraitsAsync(IReadOnlyList<PortraitRef> portraits, CancellationToken ct)
    {
        if (portraits is null)
            throw new ArgumentNullException(nameof(portraits));

        return RunInBackground(token => PrefetchPortraits(portraits, token), ct);
    }

    /// <summary>
    /// Encola trabajo de precarga tras el anterior, en un hilo de fondo y sin callbacks. El cierre
    /// (<see cref="WaitForExit"/>) lo espera, así que el trabajo puede usar la sesión sin miedo a que
    /// se libere debajo. Un fallo se traza; la cancelación termina sin ruido.
    /// </summary>
    internal Task RunInBackground(Action<CancellationToken> work, CancellationToken external = default)
    {
        if (_disposed)
            return Task.CompletedTask;

        // El token se captura al programar: Dispose pudo ya liberar el CancellationTokenSource.
        CancellationToken token = _cts.Token;
        lock (_sync)
        {
            _prefetch = _prefetch.ContinueWith(
                _ => RunPrefetchWork(work, token, external), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
            return _prefetch;
        }
    }

    private static void RunPrefetchWork(Action<CancellationToken> work, CancellationToken token,
        CancellationToken external)
    {
        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, external);
            work(linked.Token);
        }
        catch (OperationCanceledException)
        {
            // Cierre de la colección o cancelación pedida: la precarga se abandona sin ruido.
        }
        catch (ObjectDisposedException)
        {
            // El cargador se cerró antes de empezar: no hay nada que precargar.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo precargar en memoria: {ex.Message}");
        }
    }

    internal void PrefetchFaceCrops(IReadOnlyList<long> faceIds, CancellationToken ct)
    {
        foreach (long[] batch in Chunks(faceIds.Distinct().ToArray(), PrefetchBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var stored = new List<(long Id, byte[] Jpeg)>(batch.Length);
            lock (BrowserDatabase.Lock)
            lock (_dbSync)
            {
                foreach (long id in batch)
                {
                    if (_faceCache.TryGet(id) is not null)
                        continue;
                    byte[]? jpeg = _session.FaceCrops.Get(id);
                    if (jpeg is not null)
                        stored.Add((id, jpeg));
                }
            }

            foreach ((long id, byte[] jpeg) in stored)
                _faceCache.Set(id, Decode(jpeg));
        }
    }

    internal void PrefetchPortraits(IReadOnlyList<PortraitRef> portraits, CancellationToken ct)
    {
        double pixelsPerDip = _pixelsPerDip;
        foreach (PortraitRef[] batch in Chunks(portraits, PrefetchBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            var stored = new List<(long Key, byte[] Jpeg)>(batch.Length);
            lock (BrowserDatabase.Lock)
            lock (_dbSync)
            {
                foreach (PortraitRef portrait in batch)
                {
                    if (portrait.Crop is not { IsValid: true } crop)
                        continue;
                    long key = PortraitKey(portrait.FaceId, crop);
                    if (_portraitCache.TryGet(key) is not null)
                        continue;
                    byte[]? jpeg = _session.FaceCrops.Get(
                        PortraitDiskKey(portrait.FaceId, crop, pixelsPerDip));
                    if (jpeg is not null)
                        stored.Add((key, jpeg));
                }
            }

            foreach ((long key, byte[] jpeg) in stored)
                _portraitCache.Set(key, Decode(jpeg));
        }
    }

    /// <summary>
    /// Carga en la caché de memoria las miniaturas ya guardadas de las fotos indicadas, en el
    /// orden dado. No genera ninguna que falte ni que esté desactualizada.
    /// </summary>
    internal void PrefetchThumbnails(IReadOnlyList<long> photoIds, CancellationToken ct)
    {
        long[] ids = photoIds.Where(static id => id > 0).Distinct().ToArray();
        foreach (long[] batch in Chunks(ids, PrefetchBatchSize))
        {
            ct.ThrowIfCancellationRequested();
            long[] missing = batch.Where(id => _cache.TryGet(id) is null).ToArray();
            if (missing.Length == 0)
                continue;

            IReadOnlyDictionary<long, Photo> photos;
            IReadOnlyDictionary<long, (long MtimeUtc, byte[] Jpeg)> stored;
            lock (BrowserDatabase.Lock)
            lock (_dbSync)
            {
                photos = _session.Db.Catalog.GetPhotosByIds(missing);
                stored = _session.Thumbs.GetThumbs(missing);
            }

            foreach (long id in missing)
            {
                if (photos.TryGetValue(id, out Photo? photo) && !photo.Missing
                    && stored.TryGetValue(id, out (long MtimeUtc, byte[] Jpeg) thumb) && thumb.MtimeUtc == photo.MtimeUtc)
                    _cache.Set(id, Decode(thumb.Jpeg));
            }
        }
    }

    private BitmapSource CacheFaceCrop(long faceId, byte[] jpeg)
    {
        BitmapSource bitmap = Decode(jpeg);
        _faceCache.Set(faceId, bitmap);
        return bitmap;
    }

    /// <summary>Quita de la caché las miniaturas indicadas (tras reescanear o regenerar).</summary>
    public void Invalidate(IReadOnlyCollection<long> photoIds)
    {
        if (photoIds is null)
            return;

        foreach (long id in photoIds)
            _cache.Remove(id);

        // Los recortes de cara y los retratos salen de esas fotos: sin saber cuáles, se vacían.
        _faceCache.Clear();
        _portraitCache.Clear();
    }

    /// <summary>Detiene los hilos de carga y libera los recursos sin bloquear el hilo que llama.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        _signal.Release(WorkerCount);

        // No espera aquí (el hilo de interfaz no debe bloquearse); la limpieza termina cuando
        // los hilos salen, y hasta entonces nadie más usa el cargador.
        _ = Task.WhenAll(_workers).ContinueWith(_ =>
        {
            _cts.Dispose();
            _signal.Dispose();
        }, TaskScheduler.Default);
    }

    /// <summary>
    /// Espera a que los hilos de carga terminen tras <see cref="Dispose"/>; la usa el cierre de la
    /// colección para no liberar las bases mientras una miniatura se está escribiendo.
    /// </summary>
    internal bool WaitForExit(TimeSpan timeout)
    {
        try
        {
            Task pregenerate;
            Task prefetch;
            lock (_sync)
            {
                pregenerate = _pregenerate;
                prefetch = _prefetch;
            }

            return Task.WhenAll(_workers.Append(pregenerate).Append(prefetch)).Wait(timeout);
        }
        catch (AggregateException ex)
        {
            Trace.TraceWarning($"Un hilo de miniaturas terminó con error: {ex.InnerException?.Message ?? ex.Message}");
            return false;
        }
    }

    /// <summary>True cuando todos los hilos de carga han terminado.</summary>
    internal bool WorkersFinished => _workers.All(static worker => worker.IsCompleted);

    /// <summary>
    /// Retiene la cola en el hilo que llama hasta liberar el resultado: los hilos de carga no
    /// recogen nada entretanto. Solo para pruebas que necesitan una petición todavía en cola.
    /// </summary>
    internal IDisposable HoldQueue()
    {
        Monitor.Enter(_sync);
        return new QueueHold(_sync);
    }

    private sealed class QueueHold(object sync) : IDisposable
    {
        public void Dispose() => Monitor.Exit(sync);
    }

    private void WorkerLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                _signal.Wait(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            long photoId;
            List<ThumbnailRequest> requests;
            lock (_sync)
            {
                if (_queue.Count == 0)
                    continue;
                photoId = _queue.Pop();
                if (!_pending.Remove(photoId, out requests!))
                    continue;
            }

            try
            {
                (BitmapSource? bitmap, string? error) = LoadThumbnail(photoId);
                if (bitmap is null)
                {
                    string reason = error ?? "No se puede mostrar la imagen.";
                    foreach (ThumbnailRequest request in requests)
                    {
                        if (request.OnError is not null)
                            Post(() => request.OnError(reason));
                    }

                    continue;
                }

                _cache.Set(photoId, bitmap);
                foreach (ThumbnailRequest request in requests)
                    Post(() => request.OnReady(bitmap));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Trace.TraceWarning($"No puedo generar la miniatura de la foto {photoId}: {ex.Message}");
                string reason = ex.Message;
                foreach (ThumbnailRequest request in requests)
                {
                    if (request.OnError is not null)
                        Post(() => request.OnError(reason));
                }
            }
        }
    }

    private (BitmapSource? Bitmap, string? Error) LoadThumbnail(long photoId)
    {
        BitmapSource? cached = _cache.TryGet(photoId);
        if (cached is not null)
            return (cached, null);

        byte[]? jpeg;
        string path;
        long mtime;

        lock (BrowserDatabase.Lock)
        lock (_dbSync)
        {
            Photo? photo = _session.Db.Catalog.GetPhoto(photoId);
            if (photo is null)
                return (null, "No se encuentra esta foto en la colección.");
            if (photo.Missing)
                return (null, "No se encuentra el archivo de la foto.");

            mtime = photo.MtimeUtc;
            path = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
            jpeg = _session.Thumbs.Get(photo.Id, photo.MtimeUtc);
        }

        if (jpeg is null)
        {
            if (!File.Exists(path))
                return (null, "No se encuentra el archivo de la foto.");
            jpeg = ThumbnailService.Create(path, out _);
            if (!_session.ReadOnly)
            {
                lock (_dbSync)
                    _session.Thumbs.Put(photoId, jpeg, mtime);
            }
        }

        return (Decode(jpeg), null);
    }

    /// <summary>
    /// Carga una tanda fuera del hilo de interfaz: lee metadatos y miniaturas por lotes, decodifica
    /// en paralelo las que falten y devuelve los bitmaps que ha podido, en el orden pedido.
    /// </summary>
    private (List<BitmapSource> Bitmaps, string? Error) LoadBatch(long[] ids)
    {
        var results = new BitmapSource?[ids.Length];
        var missing = new List<long>();
        for (int i = 0; i < ids.Length; i++)
        {
            results[i] = _cache.TryGet(ids[i]);
            if (results[i] is null)
                missing.Add(ids[i]);
        }

        if (missing.Count > 0)
        {
            Dictionary<long, Photo> photos;
            IReadOnlyDictionary<long, (long MtimeUtc, byte[] Jpeg)> stored;
            lock (BrowserDatabase.Lock)
            lock (_dbSync)
            {
                photos = _session.Db.Catalog.GetPhotosByIds(missing).ToDictionary(pair => pair.Key, pair => pair.Value);
                stored = _session.Thumbs.GetThumbs(missing);
            }

            var toGenerate = new List<(long Id, long MtimeUtc, string Path)>();
            for (int i = 0; i < ids.Length; i++)
            {
                if (results[i] is not null || !photos.TryGetValue(ids[i], out Photo? photo) || photo.Missing)
                    continue;

                if (stored.TryGetValue(ids[i], out (long MtimeUtc, byte[] Jpeg) cached) && cached.MtimeUtc == photo.MtimeUtc)
                {
                    BitmapSource bitmap = Decode(cached.Jpeg);
                    _cache.Set(ids[i], bitmap);
                    results[i] = bitmap;
                    continue;
                }

                string path = RelPath.ToAbsolute(_session.RootPath, photo.RelPath);
                if (File.Exists(path))
                    toGenerate.Add((ids[i], photo.MtimeUtc, path));
            }

            var generated = new ConcurrentBag<(long Id, long MtimeUtc, byte[] Jpeg)>();
            Parallel.ForEach(toGenerate, new ParallelOptions { MaxDegreeOfParallelism = WorkerCount }, item =>
            {
                try
                {
                    byte[] jpeg = ThumbnailService.Create(item.Path, out _);
                    generated.Add((item.Id, item.MtimeUtc, jpeg));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Trace.TraceWarning($"No puedo generar la miniatura de la foto {item.Id}: {ex.Message}");
                }
            });

            if (!generated.IsEmpty)
            {
                var generatedList = generated.ToList();
                foreach ((long id, _, byte[] jpeg) in generatedList)
                {
                    BitmapSource bitmap = Decode(jpeg);
                    _cache.Set(id, bitmap);
                    int index = Array.IndexOf(ids, id);
                    if (index >= 0)
                        results[index] = bitmap;
                }

                if (!_session.ReadOnly)
                {
                    lock (_dbSync)
                        _session.Thumbs.PutThumbs(generatedList);
                }
            }
        }

        var bitmaps = new List<BitmapSource>(ids.Length);
        foreach (BitmapSource? bitmap in results)
        {
            if (bitmap is not null)
                bitmaps.Add(bitmap);
        }

        return (bitmaps, bitmaps.Count == 0 ? "No se puede mostrar ninguna de estas fotos." : null);
    }

    /// <summary>Recorre las fotos en lotes y genera las miniaturas que falten, sin callbacks.</summary>
    private void PregenerateCore(PregenerateItem[] items, CancellationToken token)
    {
        foreach (PregenerateItem[] batch in Chunks(items, PregenerateBatchSize))
        {
            if (token.IsCancellationRequested)
                return;
            PregenerateBatch(batch, token);
        }
    }

    /// <summary>
    /// Genera un lote sin tocar `argos.db`: la ruta y el sello ya vienen leídos de la rejilla; solo
    /// se consulta y escribe `thumbs.db`.
    /// </summary>
    private void PregenerateBatch(PregenerateItem[] batch, CancellationToken token)
    {
        long[] ids = batch.Select(static item => item.Id).ToArray();
        IReadOnlyDictionary<long, (long MtimeUtc, byte[] Jpeg)> stored;
        lock (_dbSync)
            stored = _session.Thumbs.GetThumbs(ids);

        var toGenerate = new List<PregenerateItem>();
        foreach (PregenerateItem item in batch)
        {
            if (stored.TryGetValue(item.Id, out (long MtimeUtc, byte[] Jpeg) cached) && cached.MtimeUtc == item.MtimeUtc)
                continue;
            if (File.Exists(item.AbsolutePath))
                toGenerate.Add(item);
        }

        if (toGenerate.Count == 0)
            return;

        var done = new ConcurrentBag<(long Id, long MtimeUtc, byte[] Jpeg)>();
        try
        {
            Parallel.ForEach(toGenerate,
                new ParallelOptions { MaxDegreeOfParallelism = PregenerateWorkerCount, CancellationToken = token },
                item =>
                {
                    try
                    {
                        byte[] jpeg = ThumbnailService.Create(item.AbsolutePath, out _);
                        done.Add((item.Id, item.MtimeUtc, jpeg));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        Trace.TraceWarning($"No puedo pregenerar la miniatura de la foto {item.Id}: {ex.Message}");
                    }
                });
        }
        catch (OperationCanceledException)
        {
            // Cierre de la colección: la pregeneración se abandona sin ruido.
            return;
        }

        if (done.IsEmpty || token.IsCancellationRequested)
            return;

        lock (_dbSync)
        {
            if (!token.IsCancellationRequested)
                _session.Thumbs.PutThumbs(done.ToList());
        }
    }

    /// <summary>Datos de una foto que la pregeneración necesita, leídos una sola vez de `argos.db`.</summary>
    private readonly record struct PregenerateItem(long Id, long MtimeUtc, string AbsolutePath);

    private static IEnumerable<T[]> Chunks<T>(IReadOnlyList<T> values, int size)
    {
        for (int i = 0; i < values.Count; i += size)
        {
            var chunk = new T[Math.Min(size, values.Count - i)];
            for (int j = 0; j < chunk.Length; j++)
                chunk[j] = values[i + j];
            yield return chunk;
        }
    }

    private static int LongSideForCrop(Photo photo) => Math.Max(512, Math.Max(photo.Width, photo.Height));

    /// <summary>
    /// Lado largo al que decodificar la foto para que el recorte del retrato tenga píxeles
    /// suficientes a la escala de pantalla, sin decodificar la foto entera. Devuelve el lado largo
    /// de la foto (nunca la amplía).
    /// </summary>
    internal static int DecodeLongSideForPortrait(int photoWidth, int photoHeight, CoverCrop crop,
        double pixelsPerDip)
    {
        if (photoWidth <= 0)
            throw new ArgumentOutOfRangeException(nameof(photoWidth), "El ancho de la foto debe ser positivo.");
        if (photoHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(photoHeight), "El alto de la foto debe ser positivo.");
        if (!crop.IsValid)
            throw new ArgumentException("El rectángulo de recorte no cabe dentro de la foto.", nameof(crop));
        if (!(pixelsPerDip > 0) || !double.IsFinite(pixelsPerDip))
            throw new ArgumentOutOfRangeException(nameof(pixelsPerDip), "La escala debe ser positiva.");

        double outputLongSide = Math.Max(1.0, PortraitLongSide * pixelsPerDip);
        double cropAspect = crop.Width * photoWidth / (crop.Height * photoHeight);
        double targetWidth = cropAspect >= 1 ? outputLongSide : outputLongSide * cropAspect;
        double targetHeight = cropAspect >= 1 ? outputLongSide / cropAspect : outputLongSide;
        double requiredWidth = targetWidth / crop.Width;
        double requiredHeight = targetHeight / crop.Height;

        double needed = photoWidth >= photoHeight
            ? Math.Max(requiredWidth, requiredHeight * photoWidth / photoHeight)
            : Math.Max(requiredHeight, requiredWidth * photoHeight / photoWidth);

        int originalLongSide = Math.Max(photoWidth, photoHeight);
        return Math.Clamp((int)Math.Ceiling(needed), 1, originalLongSide);
    }

    private static byte[] EncodePortrait(BitmapSource source, double pixelsPerDip)
    {
        int maxLongSide = Math.Max(1, (int)Math.Round(PortraitLongSide * pixelsPerDip));
        BitmapSource scaled = ScaleToLongSide(source, maxLongSide);

        // El JPEG guarda el DPI: a 2 ppp, 288 × 384 píxeles se siguen viendo a 144 × 192 DIP.
        double dpi = 96 * pixelsPerDip;
        BitmapSource withDpi = WithDpi(scaled, dpi);

        var encoder = new JpegBitmapEncoder { QualityLevel = ThumbnailService.JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(withDpi));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static BitmapSource ScaleToLongSide(BitmapSource source, int maxLongSide)
    {
        int longSide = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longSide <= maxLongSide || longSide <= 0)
            return source;

        double scale = (double)maxLongSide / longSide;
        var transformed = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        transformed.Freeze();
        return transformed;
    }

    private static BitmapSource WithDpi(BitmapSource source, double dpi)
    {
        if (Math.Abs(source.DpiX - dpi) < 0.01 && Math.Abs(source.DpiY - dpi) < 0.01)
            return source;

        int stride = (source.PixelWidth * source.Format.BitsPerPixel + 7) / 8;
        byte[] pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        BitmapSource result = BitmapSource.Create(source.PixelWidth, source.PixelHeight, dpi, dpi,
            source.Format, source.Palette, pixels, stride);
        result.Freeze();
        return result;
    }

    internal static double DetectPixelsPerDip()
    {
        try
        {
            if (Application.Current?.MainWindow is Visual visual)
                return VisualTreeHelper.GetDpi(visual).DpiScaleX;
        }
        catch (InvalidOperationException)
        {
            // Sin hilo de interfaz no se puede consultar el DPI; queda a 1 y se ajusta desde la vista.
        }

        return 1.0;
    }

    private static BitmapSource CropFace(BitmapSource source, NormRect rect)
    {
        int x = (int)Math.Round(rect.X * source.PixelWidth);
        int y = (int)Math.Round(rect.Y * source.PixelHeight);
        int w = (int)Math.Round(rect.W * source.PixelWidth);
        int h = (int)Math.Round(rect.H * source.PixelHeight);

        x = Math.Clamp(x, 0, Math.Max(0, source.PixelWidth - 1));
        y = Math.Clamp(y, 0, Math.Max(0, source.PixelHeight - 1));
        w = Math.Clamp(w, 1, source.PixelWidth - x);
        h = Math.Clamp(h, 1, source.PixelHeight - y);

        var crop = new CroppedBitmap(source, new Int32Rect(x, y, w, h));
        crop.Freeze();
        return crop;
    }

    private static byte[] EncodeJpeg(BitmapSource source, int maxLongSide)
    {
        BitmapSource scaled = source;
        int longSide = Math.Max(source.PixelWidth, source.PixelHeight);
        if (longSide > maxLongSide && longSide > 0)
        {
            double scale = (double)maxLongSide / longSide;
            var transformed = new TransformedBitmap(source, new System.Windows.Media.ScaleTransform(scale, scale));
            transformed.Freeze();
            scaled = transformed;
        }

        var encoder = new JpegBitmapEncoder { QualityLevel = ThumbnailService.JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(scaled));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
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

    private void Post(Action action)
    {
        Dispatcher? dispatcher = _dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        dispatcher.BeginInvoke(action);
    }

    /// <summary>Caché de bitmaps con política de descarte del menos usado recientemente.</summary>
    private sealed class LruCache
    {
        private readonly int _capacity;
        private readonly Dictionary<long, LinkedListNode<Entry>> _items;
        private readonly LinkedList<Entry> _order = new();

        public LruCache(int capacity)
        {
            _capacity = capacity;
            _items = new Dictionary<long, LinkedListNode<Entry>>(capacity);
        }

        public BitmapSource? TryGet(long key)
        {
            lock (_order)
            {
                if (!_items.TryGetValue(key, out LinkedListNode<Entry>? node))
                    return null;
                Touch(node);
                return node.Value.Value;
            }
        }

        public void Set(long key, BitmapSource value)
        {
            lock (_order)
            {
                if (_items.TryGetValue(key, out LinkedListNode<Entry>? node))
                {
                    node.Value.Value = value;
                    Touch(node);
                    return;
                }

                if (_items.Count >= _capacity)
                {
                    LinkedListNode<Entry> oldest = _order.Last!;
                    _order.RemoveLast();
                    _items.Remove(oldest.Value.Key);
                }

                _items[key] = _order.AddFirst(new Entry(key, value));
            }
        }

        public void Clear()
        {
            lock (_order)
            {
                _items.Clear();
                _order.Clear();
            }
        }

        public void Remove(long key)
        {
            lock (_order)
            {
                if (_items.Remove(key, out LinkedListNode<Entry>? node))
                    _order.Remove(node);
            }
        }

        private void Touch(LinkedListNode<Entry> node)
        {
            _order.Remove(node);
            _order.AddFirst(node);
        }

        private sealed class Entry
        {
            public Entry(long key, BitmapSource value)
            {
                Key = key;
                Value = value;
            }

            public long Key { get; }

            public BitmapSource Value { get; set; }
        }
    }
}

/// <summary>
/// Petición concreta de una miniatura devuelta por <see cref="ThumbnailLoader.Request"/>. Se usa
/// como testigo para cancelar solo esa petición.
/// </summary>
public sealed class ThumbnailRequest
{
    internal ThumbnailRequest(long photoId, Action<BitmapSource> onReady, Action<string>? onError)
    {
        PhotoId = photoId;
        OnReady = onReady;
        OnError = onError;
    }

    internal long PhotoId { get; }

    internal Action<BitmapSource> OnReady { get; }

    internal Action<string>? OnError { get; }
}
