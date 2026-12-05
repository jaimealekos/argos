using System.Numerics;
using Argos.Core.Storage;

namespace Argos.Core.Queries;

/// <summary>Grupo de fotos casi duplicadas por huella perceptual.</summary>
public sealed record DuplicateGroup(IReadOnlyList<long> PhotoIds, int MaxDistance);

/// <summary>Agrupa fotos por distancia de Hamming de su huella perceptual (phash).</summary>
public static class Duplicates
{
    private const int BlockCount = 4;
    private const int BlockBits = 16;
    private const int BlockMask = 0xFFFF;

    /// <summary>Distancia máxima admitida: con 4 bloques de 16 bits se garantiza hallar hasta 15.</summary>
    public const int MaxSupportedDistance = (BlockCount * BlockBits) / 4 - 1;

    /// <summary>
    /// Agrupa las fotos a distancia de Hamming menor o igual que <paramref name="maxDistance"/>
    /// mediante bloques de 16 bits; ignora las fotos sin phash.
    /// </summary>
    public static IReadOnlyList<DuplicateGroup> Find(CatalogDb db, int maxDistance = 6)
    {
        if (db is null)
            throw new ArgumentNullException(nameof(db));
        if (maxDistance < 0 || maxDistance > MaxSupportedDistance)
            throw new ArgumentOutOfRangeException(nameof(maxDistance), maxDistance,
                $"La distancia debe estar entre 0 y {MaxSupportedDistance}.");

        var photos = new List<(long Id, ulong Hash)>();
        using (var cmd = db.Catalog.Connection.CreateCommand())
        {
            cmd.CommandText = "SELECT id, phash FROM photos WHERE phash IS NOT NULL;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                photos.Add((reader.GetInt64(0), unchecked((ulong)reader.GetInt64(1))));
        }

        if (photos.Count < 2)
            return Array.Empty<DuplicateGroup>();

        var parent = new int[photos.Count];
        for (int index = 0; index < parent.Length; index++)
            parent[index] = index;

        // Con 4 bloques y distancia d, algún bloque difiere en floor(d/4) bits o menos (palomar).
        int tolerance = Math.Min(maxDistance / BlockCount, BlockBits);
        var buckets = new Dictionary<ushort, List<int>>[BlockCount];
        for (int block = 0; block < BlockCount; block++)
            buckets[block] = new Dictionary<ushort, List<int>>();

        for (int index = 0; index < photos.Count; index++)
        {
            ulong hash = photos[index].Hash;
            for (int block = 0; block < BlockCount; block++)
            {
                ushort value = (ushort)((hash >> (BlockBits * block)) & BlockMask);
                AddVariants(buckets[block], value, tolerance, index);
            }
        }

        for (int index = 0; index < photos.Count; index++)
        {
            ulong hash = photos[index].Hash;
            for (int block = 0; block < BlockCount; block++)
            {
                ushort value = (ushort)((hash >> (BlockBits * block)) & BlockMask);
                if (!buckets[block].TryGetValue(value, out List<int>? candidates))
                    continue;
                foreach (int other in candidates)
                {
                    if (other <= index)
                        continue;
                    if (Distance(hash, photos[other].Hash) <= maxDistance)
                        Union(parent, index, other);
                }
            }
        }

        var groups = new Dictionary<int, List<int>>();
        for (int index = 0; index < photos.Count; index++)
        {
            int root = FindRoot(parent, index);
            if (!groups.TryGetValue(root, out List<int>? members))
            {
                members = [];
                groups[root] = members;
            }
            members.Add(index);
        }

        var result = new List<DuplicateGroup>();
        foreach (List<int> members in groups.Values)
        {
            if (members.Count < 2)
                continue;
            members.Sort();
            long[] ids = members.Select(index => photos[index].Id).ToArray();
            result.Add(new DuplicateGroup(ids, GroupMaxDistance(photos, members)));
        }

        result.Sort(static (a, b) => a.PhotoIds[0].CompareTo(b.PhotoIds[0]));
        return result;
    }

    /// <summary>Añade el valor y todas sus variantes con hasta <paramref name="tolerance"/> bits cambiados.</summary>
    private static void AddVariants(Dictionary<ushort, List<int>> bucket, ushort value, int tolerance, int index)
    {
        Add(bucket, value, index);
        if (tolerance <= 0)
            return;

        for (int first = 0; first < BlockBits; first++)
        {
            ushort oneBit = (ushort)(value ^ (1 << first));
            Add(bucket, oneBit, index);
            if (tolerance < 2)
                continue;

            for (int second = first + 1; second < BlockBits; second++)
            {
                ushort twoBits = (ushort)(oneBit ^ (1 << second));
                Add(bucket, twoBits, index);
                if (tolerance < 3)
                    continue;

                for (int third = second + 1; third < BlockBits; third++)
                    Add(bucket, (ushort)(twoBits ^ (1 << third)), index);
            }
        }
    }

    private static void Add(Dictionary<ushort, List<int>> bucket, ushort value, int index)
    {
        if (!bucket.TryGetValue(value, out List<int>? list))
        {
            list = [];
            bucket[value] = list;
        }
        list.Add(index);
    }

    private static int GroupMaxDistance(List<(long Id, ulong Hash)> photos, List<int> members)
    {
        int maximum = 0;
        for (int i = 0; i < members.Count; i++)
        {
            for (int j = i + 1; j < members.Count; j++)
            {
                int distance = Distance(photos[members[i]].Hash, photos[members[j]].Hash);
                if (distance > maximum)
                    maximum = distance;
            }
        }
        return maximum;
    }

    private static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    private static int FindRoot(int[] parent, int index)
    {
        int root = index;
        while (parent[root] != root)
            root = parent[root];
        while (parent[index] != root)
        {
            int next = parent[index];
            parent[index] = root;
            index = next;
        }
        return root;
    }

    private static void Union(int[] parent, int a, int b)
    {
        int rootA = FindRoot(parent, a);
        int rootB = FindRoot(parent, b);
        if (rootA != rootB)
            parent[rootB] = rootA;
    }
}
