using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Argos.Core.Collections;
using Argos.Core.Dates;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.App.Memory;

/// <summary>Apoyo común de los ViewModels del módulo de memoria: textos y lecturas compartidas.</summary>
internal static class MemorySupport
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Duración en formato «m:ss», por ejemplo 83000 → «1:23».</summary>
    public static string FormatDuration(int milliseconds)
    {
        TimeSpan time = TimeSpan.FromMilliseconds(Math.Max(0, milliseconds));
        return $"{(int)time.TotalMinutes}:{time.Seconds:D2}";
    }

    /// <summary>Marca UNIX en fecha local «12 oct 2026, 18:40».</summary>
    public static string FormatWhen(long unixSeconds) =>
        DateTimeOffset.FromUnixTimeSeconds(unixSeconds).ToLocalTime()
            .ToString("d MMM yyyy, HH:mm", Spanish);

    /// <summary>Tamaño legible «2,4 MB».</summary>
    public static string FormatSize(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB" };
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{value:0} {units[unit]}"
            : $"{value.ToString("0.#", Spanish)} {units[unit]}";
    }

    /// <summary>Dimensiones «1.600 × 1.200».</summary>
    public static string FormatDimensions(int width, int height) =>
        $"{width.ToString("N0", Spanish)} × {height.ToString("N0", Spanish)}";

    /// <summary>
    /// Fecha de la foto para la entrevista: la de la carpeta si la lleva en el nombre,
    /// si no la del EXIF y, si no hay ninguna, «Sin fecha».
    /// </summary>
    public static string DateText(CollectionSession session, Photo photo)
    {
        Folder? folder = session.Db.Catalog.GetFolder(RelPath.Parent(photo.RelPath));
        if (folder is not null && FolderDate.TryParse(folder.Name) is { } folderDate)
            return Capitalize(folderDate.ToDisplay(Spanish));

        if (EffectiveDate.FromTaken(photo.Taken) is { } taken)
            return taken.ToText(Spanish) ?? string.Empty;

        return "Sin fecha";
    }

    /// <summary>Nombres de las personas confirmadas en una foto, sin repetir y en orden natural.</summary>
    public static IReadOnlyList<string> PeopleNames(CollectionSession session, long photoId)
    {
        var names = new List<string>();
        foreach (Face face in session.Db.Catalog.GetFacesForPhoto(photoId))
        {
            if (face.State != FaceState.Confirmed || face.PersonId is not long personId)
                continue;

            string? name = session.Db.Catalog.GetPerson(personId)?.Name;
            if (!string.IsNullOrWhiteSpace(name) && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                names.Add(name);
        }

        names.Sort(NaturalComparer.Instance);
        return names;
    }

    /// <summary>«Carlos, Fátima y 2 más», «Carlos y Fátima», «Carlos» o «¿Quiénes son?».</summary>
    public static string PeopleText(IReadOnlyList<string> names) => names.Count switch
    {
        0 => "¿Quiénes son?",
        1 => names[0],
        2 => $"{names[0]} y {names[1]}",
        _ => $"{names[0]}, {names[1]} y {names.Count - 2} más",
    };

    /// <summary>Ejecuta una acción en el hilo de interfaz si hay aplicación; si no, en el actual.</summary>
    public static void Post(Action action)
    {
        if (action is null)
            throw new ArgumentNullException(nameof(action));

        Dispatcher? dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.CheckAccess())
            dispatcher.Invoke(action);
        else
            action();
    }

    private static string Capitalize(string text) =>
        string.IsNullOrEmpty(text) ? text : char.ToUpper(text[0], Spanish) + text[1..];
}

/// <summary>Progreso que notifica en el hilo que informa, sin cambiar de contexto.</summary>
internal sealed class CallbackProgress<T> : IProgress<T>
{
    private readonly Action<T> _report;

    public CallbackProgress(Action<T> report) => _report = report ?? throw new ArgumentNullException(nameof(report));

    /// <inheritdoc />
    public void Report(T value) => _report(value);
}
