using Argos.Core.Audio;

namespace Argos.App.Audio;

/// <summary>Caché en memoria de las ondas ya cargadas: 64 entradas, la más antigua se descarta.</summary>
public static class WaveformCache
{
    /// <summary>Número máximo de ondas en memoria.</summary>
    public const int Capacity = 64;

    private static readonly object Gate = new();
    private static readonly LinkedList<string> Order = new();
    private static readonly Dictionary<string, (LinkedListNode<string> Node, WaveformPeaks Peaks)> Items =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Devuelve la onda de un fichero si ya está en memoria.</summary>
    public static WaveformPeaks? TryGet(string path)
    {
        lock (Gate)
        {
            if (!Items.TryGetValue(path, out (LinkedListNode<string> Node, WaveformPeaks Peaks) entry))
                return null;
            Order.Remove(entry.Node);
            Order.AddFirst(entry.Node);
            return entry.Peaks;
        }
    }

    /// <summary>Guarda una onda y recorta la entrada más antigua si pasa del tope.</summary>
    public static void Add(string path, WaveformPeaks peaks)
    {
        lock (Gate)
        {
            if (Items.TryGetValue(path, out (LinkedListNode<string> Node, WaveformPeaks Peaks) existing))
            {
                Order.Remove(existing.Node);
                Items.Remove(path);
            }

            LinkedListNode<string> node = Order.AddFirst(path);
            Items[path] = (node, peaks);
            while (Items.Count > Capacity && Order.Last is { } last)
            {
                Order.RemoveLast();
                Items.Remove(last.Value);
            }
        }
    }

    /// <summary>Vacía la caché; lo usan las pruebas.</summary>
    public static void Clear()
    {
        lock (Gate)
        {
            Items.Clear();
            Order.Clear();
        }
    }
}
