namespace Argos.Core.Geo;

/// <summary>Grupo de fotos del mapa en un zoom.</summary>
/// <param name="Lat">Latitud del centroide ponderado.</param>
/// <param name="Lon">Longitud del centroide ponderado.</param>
/// <param name="Count">Fotos del grupo.</param>
/// <param name="RepresentativePhotoId">Foto de mayor prioridad del grupo.</param>
/// <param name="ClusterId">Identificador del grupo; para una sola foto, su id en negativo.</param>
/// <param name="IsSinglePhoto">Verdadero si el grupo es una sola foto.</param>
public sealed record GeoCluster(double Lat, double Lon, int Count, long RepresentativePhotoId,
    long ClusterId, bool IsSinglePhoto);

/// <summary>
/// Agrupación jerárquica por radio en píxeles al estilo de «supercluster»: por cada zoom se
/// funden los grupos del zoom siguiente que caen dentro del radio.
/// </summary>
public sealed class ClusterIndex
{
    private readonly int _radiusPx;
    private readonly int _minZoom;
    private readonly int _maxZoom;
    private readonly List<Node> _leaves;
    private readonly Dictionary<int, List<Node>> _levels = new();
    private readonly Dictionary<long, Node> _byId = new();
    private readonly Bounds? _allBounds;
    private long _nextClusterId = 1;

    /// <summary>Construye el índice de los puntos dados.</summary>
    public ClusterIndex(IReadOnlyList<GeoPoint> points, int radiusPx = 60, int minZoom = 0, int maxZoom = 19)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (radiusPx <= 0)
            throw new ArgumentOutOfRangeException(nameof(radiusPx), radiusPx, "El radio debe ser mayor que cero.");
        if (minZoom < 0)
            throw new ArgumentOutOfRangeException(nameof(minZoom), minZoom, "El zoom mínimo no puede ser negativo.");
        if (maxZoom < minZoom)
            throw new ArgumentOutOfRangeException(nameof(maxZoom), maxZoom, "El zoom máximo no puede ser menor que el mínimo.");

        _radiusPx = radiusPx;
        _minZoom = minZoom;
        _maxZoom = maxZoom;

        _leaves = new List<Node>(points.Count);
        foreach (GeoPoint point in points)
        {
            var (x, y) = WebMercator.ToWorld(point.Lat, point.Lon);
            var leaf = new Node(-point.PhotoId, x, y, point.Lat, point.Lon, 1, point.Rank, point.PhotoId,
                new Bounds(x, x, point.Lat, point.Lat))
            {
                ExpansionZoom = maxZoom + 1,
            };
            _leaves.Add(leaf);
            _byId[leaf.Id] = leaf;
        }

        if (_leaves.Count > 0)
        {
            Bounds all = _leaves[0].Bounds;
            for (int index = 1; index < _leaves.Count; index++)
                all = all.Union(_leaves[index].Bounds);
            _allBounds = all;
        }

        List<Node> current = _leaves;
        for (int zoom = maxZoom; zoom >= minZoom; zoom--)
        {
            current = ClusterLevel(current, zoom);
            _levels[zoom] = current;
        }
    }

    /// <summary>Número de fotos con GPS indexadas.</summary>
    public int Count => _leaves.Count;

    /// <summary>Grupos del zoom dado cuyo centro cae en el rectángulo, con un radio de margen.</summary>
    public IReadOnlyList<GeoCluster> GetClusters(double west, double south, double east, double north, int zoom)
    {
        if (!_levels.TryGetValue(ClampZoom(zoom), out List<Node>? nodes) || nodes.Count == 0)
            return Array.Empty<GeoCluster>();

        var result = new List<GeoCluster>();
        View view = View.Create(west, south, east, north, RadiusWorld(ClampZoom(zoom)));
        foreach (Node node in nodes)
        {
            if (view.Contains(node.X, node.Y))
            {
                result.Add(new GeoCluster(node.Lat, node.Lon, node.Count, node.RepresentativePhotoId,
                    node.Id, node.IsSingle));
            }
        }
        return result;
    }

    /// <summary>Todas las fotos del grupo.</summary>
    public IReadOnlyList<long> GetPhotoIds(long clusterId)
    {
        Node node = Find(clusterId);
        List<long> ids = node.PhotoIds ??= CollectPhotoIds(node);
        return ids.ToArray();
    }

    /// <summary>Primer zoom en que el grupo se separa; MaxZoom+1 si no se separa nunca.</summary>
    public int GetExpansionZoom(long clusterId) => Find(clusterId).ExpansionZoom;

    /// <summary>Rectángulo que cubre todas las fotos del grupo.</summary>
    public (double West, double South, double East, double North) GetBounds(long clusterId)
    {
        Bounds bounds = Find(clusterId).Bounds;
        (double west, double east) = bounds.ToLon();
        return (west, bounds.South, east, bounds.North);
    }

    /// <summary>Rectángulo que cubre todas las fotos, o null si no hay ninguna.</summary>
    public (double West, double South, double East, double North)? GetAllBounds()
    {
        if (_allBounds is not Bounds bounds)
            return null;

        (double west, double east) = bounds.ToLon();
        return (west, bounds.South, east, bounds.North);
    }

    /// <summary>Fotos sueltas dentro del rectángulo.</summary>
    public IReadOnlyList<long> GetPhotoIdsIn(double west, double south, double east, double north)
    {
        var ids = new List<long>();
        foreach (Node leaf in _leaves)
        {
            if (leaf.Lat >= south && leaf.Lat <= north && InLon(leaf.Lon, west, east))
                ids.Add(leaf.RepresentativePhotoId);
        }
        return ids;
    }

    private List<Node> ClusterLevel(List<Node> input, int zoom)
    {
        if (input.Count == 0)
            return input;

        double radius = RadiusWorld(zoom);
        int cells = Math.Max(1, (int)Math.Floor(1 / radius));
        var grid = new Dictionary<long, List<Node>>(input.Count);

        foreach (Node node in input)
            node.CreatedInLevel = false;

        foreach (Node node in input)
        {
            int cx = Cell(node.X, cells);
            int cy = CellY(node.Y, cells);
            Node? best = null;
            double bestDistance = radius * radius;

            for (int dy = -1; dy <= 1; dy++)
            {
                int y = cy + dy;
                if (y < 0 || y >= cells)
                    continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int x = Mod(cx + dx, cells);
                    if (!grid.TryGetValue(Pack(x, y), out List<Node>? candidates))
                        continue;
                    foreach (Node candidate in candidates)
                    {
                        double distance = DistanceSquared(node, candidate);
                        if (distance <= bestDistance)
                        {
                            bestDistance = distance;
                            best = candidate;
                        }
                    }
                }
            }

            if (best is null)
            {
                Add(grid, node, cells);
                continue;
            }

            Remove(grid, best);
            if (best.CreatedInLevel)
            {
                Merge(best, node);
                Add(grid, best, cells);
            }
            else
            {
                var cluster = new Node(NextClusterId(), 0, 0, 0, 0, 0, 0, 0, new Bounds(0, 0, 0, 0))
                {
                    CreatedInLevel = true,
                };
                Merge(cluster, best);
                Merge(cluster, node);
                cluster.ExpansionZoom = zoom == _maxZoom ? _maxZoom + 1 : zoom + 1;
                _byId[cluster.Id] = cluster;
                Add(grid, cluster, cells);
            }
        }

        var output = new List<Node>(input.Count);
        var seen = new HashSet<Node>();
        foreach (List<Node> list in grid.Values)
        {
            foreach (Node node in list)
            {
                if (seen.Add(node))
                    output.Add(node);
            }
        }
        return output;
    }

    private static void Merge(Node cluster, Node node)
    {
        if (cluster.Children is null)
            cluster.Children = new List<Node>(2);

        int previousCount = cluster.Count;
        long count = cluster.Count + node.Count;
        if (previousCount == 0)
        {
            cluster.X = node.X;
            cluster.Y = node.Y;
            cluster.Bounds = node.Bounds;
        }
        else
        {
            double nodeX = Unwrap(node.X, cluster.X);
            cluster.X = Modulo((cluster.X * previousCount + nodeX * node.Count) / count);
            cluster.Y = (cluster.Y * previousCount + node.Y * node.Count) / count;
            cluster.Bounds = cluster.Bounds.Union(node.Bounds);
        }

        (double lat, double lon) = WebMercator.FromWorld(cluster.X, cluster.Y);
        cluster.Lat = lat;
        cluster.Lon = lon;
        cluster.Count = (int)count;
        if (previousCount == 0 || node.Rank > cluster.Rank)
        {
            cluster.Rank = node.Rank;
            cluster.RepresentativePhotoId = node.RepresentativePhotoId;
        }
        cluster.Children!.Add(node);
        cluster.PhotoIds = null;
    }

    private void Add(Dictionary<long, List<Node>> grid, Node node, int cells)
    {
        long key = Pack(Cell(node.X, cells), CellY(node.Y, cells));
        node.GridKey = key;
        if (!grid.TryGetValue(key, out List<Node>? list))
        {
            list = new List<Node>();
            grid[key] = list;
        }
        list.Add(node);
    }

    private static void Remove(Dictionary<long, List<Node>> grid, Node node)
    {
        if (grid.TryGetValue(node.GridKey, out List<Node>? list))
        {
            list.Remove(node);
            if (list.Count == 0)
                grid.Remove(node.GridKey);
        }
    }

    private static int Cell(double value, int cells) =>
        Math.Clamp((int)Math.Floor(value * cells), 0, cells - 1);

    private static int CellY(double value, int cells) => Cell(value, cells);

    private static int Mod(int value, int modulus)
    {
        int result = value % modulus;
        return result < 0 ? result + modulus : result;
    }

    private static long Pack(int x, int y) => ((long)y << 32) ^ (uint)x;

    private static double DistanceSquared(Node a, Node b)
    {
        double dx = Math.Abs(a.X - b.X);
        if (dx > 0.5)
            dx = 1 - dx;
        double dy = a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static double Unwrap(double x, double reference)
    {
        double difference = x - reference;
        if (difference > 0.5)
            return x - 1;
        if (difference < -0.5)
            return x + 1;
        return x;
    }

    private double RadiusWorld(int zoom) => _radiusPx / (WebMercator.TileSize * Math.Pow(2, zoom));

    private int ClampZoom(int zoom) => Math.Clamp(zoom, _minZoom, _maxZoom);

    private long NextClusterId() => _nextClusterId++;

    private Node Find(long clusterId) =>
        _byId.TryGetValue(clusterId, out Node? node)
            ? node
            : throw new InvalidOperationException($"No existe el grupo {clusterId} en el índice del mapa.");

    private static List<long> CollectPhotoIds(Node node)
    {
        var ids = new List<long>(node.Count);
        Collect(node, ids);
        return ids;
    }

    private static void Collect(Node node, List<long> ids)
    {
        if (node.Children is null || node.Children.Count == 0)
        {
            ids.Add(node.RepresentativePhotoId);
            return;
        }

        foreach (Node child in node.Children)
            Collect(child, ids);
    }

    private readonly record struct View(bool AllX, double XStart, double XEnd, double YNorth, double YSouth)
    {
        public static View Create(double west, double south, double east, double north, double margin)
        {
            double yNorth = WebMercator.ToWorld(north, 0).Y - margin;
            double ySouth = WebMercator.ToWorld(south, 0).Y + margin;
            if (east - west >= 360)
                return new View(true, 0, 0, yNorth, ySouth);

            double xWest = WebMercator.ToWorld(0, west).X;
            double xEast = WebMercator.ToWorld(0, east).X;
            double start = xWest - margin;
            double end = west > east ? xEast + 1 + margin : xEast + margin;
            return new View(false, start, end, yNorth, ySouth);
        }

        public bool Contains(double x, double y) =>
            y >= YNorth && y <= YSouth && (AllX || InXRange(x, XStart, XEnd));
    }

    private static bool InXRange(double value, double start, double end)
    {
        double width = end - start;
        if (width >= 1)
            return true;

        start = Modulo(start);
        end = Modulo(end);
        return start <= end
            ? value >= start && value <= end
            : value >= start || value <= end;
    }

    private static double Modulo(double value)
    {
        double result = value % 1;
        return result < 0 ? result + 1 : result;
    }

    private static bool InLon(double lon, double west, double east) =>
        west <= east
            ? lon >= west && lon <= east
            : lon >= west || lon <= east;

    private sealed class Node
    {
        public Node(long id, double x, double y, double lat, double lon, int count, long rank,
            long representativePhotoId, Bounds bounds)
        {
            Id = id;
            X = x;
            Y = y;
            Lat = lat;
            Lon = lon;
            Count = count;
            Rank = rank;
            RepresentativePhotoId = representativePhotoId;
            Bounds = bounds;
        }

        public long Id { get; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Lat { get; set; }
        public double Lon { get; set; }
        public int Count { get; set; }
        public long Rank { get; set; }
        public long RepresentativePhotoId { get; set; }
        public Bounds Bounds { get; set; }
        public List<Node>? Children { get; set; }
        public List<long>? PhotoIds { get; set; }
        public int ExpansionZoom { get; set; }
        public bool CreatedInLevel { get; set; }
        public long GridKey { get; set; }

        public bool IsSingle => Count == 1;
    }

    private readonly record struct Bounds(double WestX, double EastX, double South, double North)
    {
        public double Width => EastX - WestX;

        public Bounds Union(Bounds other)
        {
            Bounds best = default;
            double bestWidth = double.MaxValue;
            for (int shift = -1; shift <= 1; shift++)
            {
                double start = Math.Min(WestX, other.WestX + shift);
                double end = Math.Max(EastX, other.EastX + shift);
                double width = end - start;
                if (width < bestWidth)
                {
                    bestWidth = width;
                    best = new Bounds(start, end, Math.Min(South, other.South), Math.Max(North, other.North));
                }
            }

            return bestWidth >= 1
                ? new Bounds(0, 1, best.South, best.North)
                : best;
        }

        public (double West, double East) ToLon()
        {
            if (Width >= 1)
                return (-180, 180);

            double west = WebMercator.FromWorld(Modulo(WestX), 0).Lon;
            double east = WebMercator.FromWorld(Modulo(EastX), 0).Lon;
            return (west, east);
        }
    }
}
