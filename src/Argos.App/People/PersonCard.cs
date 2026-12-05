using System.Globalization;
using System.Windows.Media.Imaging;
using Argos.Core.Collections;
using Argos.Core.Queries;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.People;

/// <summary>
/// Retrato de una persona en la rejilla de Personas (docs/DISENO.md §8.4): nombre, número de
/// fotos y años de vida, con el recorte de su cara de portada cuando ya se ha cargado.
/// </summary>
public sealed partial class PersonCard : ObservableObject
{
    private static readonly CultureInfo Spanish = new("es-ES");

    /// <summary>Crea la tarjeta a partir del resumen que da <see cref="PeopleStats"/>.</summary>
    public PersonCard(PersonSummary summary)
    {
        PersonId = summary.PersonId;
        Name = summary.Name;
        PhotoCount = summary.PhotoCount;
        FirstYear = summary.FirstYear;
        LastYear = summary.LastYear;
        CoverFaceId = summary.CoverFaceId;
        CoverCrop = summary.CoverCrop;
        YearsText = BuildYearsText(summary.FirstYear, summary.LastYear);
        Initials = BuildInitials(summary.Name);
    }

    /// <summary>Identificador de la persona.</summary>
    public long PersonId { get; }

    /// <summary>Nombre.</summary>
    public string Name { get; }

    /// <summary>Número de fotos en que aparece confirmada.</summary>
    public int PhotoCount { get; }

    /// <summary>«de 1958 a 2019», «en 1968» o null si no hay fotos fechadas.</summary>
    public string? YearsText { get; }

    /// <summary>Iniciales para el círculo cuando todavía no hay retrato.</summary>
    public string Initials { get; }

    /// <summary>«1.234 fotos» o «1 foto».</summary>
    public string PhotosText => PhotoCount == 1 ? "1 foto" : $"{PhotoCount.ToString("N0", Spanish)} fotos";

    /// <summary>Nombre accesible de la ficha: «Carlos, 1.234 fotos, de 1958 a 2019».</summary>
    public string AccessibleName => YearsText is null
        ? $"{Name}, {PhotosText}"
        : $"{Name}, {PhotosText}, {YearsText}";

    /// <summary>Cara de la portada, para pedir el recorte al cargador.</summary>
    internal long? CoverFaceId { get; }

    /// <summary>Encuadre guardado del retrato; null = recorte de la cara como antes.</summary>
    internal CoverCrop? CoverCrop { get; }

    /// <summary>Primer año con fotos, para ordenar; null si no aparece en ninguna fechada.</summary>
    internal int? FirstYear { get; }

    /// <summary>Último año con fotos; null si no aparece en ninguna fechada.</summary>
    internal int? LastYear { get; }

    /// <summary>Recorte redondo de la cara de portada; null hasta que se carga (o si no hay cara).</summary>
    [ObservableProperty]
    private BitmapSource? portrait;

    private static string? BuildYearsText(int? first, int? last) => (first, last) switch
    {
        (int from, int to) when from == to => $"en {from}",
        (int from, int to) => $"de {from} a {to}",
        (int from, null) => $"en {from}",
        (null, int to) => $"en {to}",
        _ => null,
    };

    /// <summary>Iniciales con la regla de docs/DISENO.md §8.4, sin partículas («de la», «y»…).</summary>
    internal static string BuildInitials(string name)
    {
        string[] significant = name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !Particles.Contains(word, StringComparer.OrdinalIgnoreCase))
            .ToArray();

        return significant.Length switch
        {
            0 => string.Empty,
            1 => FirstLetter(significant[0]),
            _ => FirstLetter(significant[0]) + FirstLetter(significant[1]),
        };
    }

    private static string FirstLetter(string word) => word[..1].ToUpperInvariant();

    private static readonly string[] Particles = ["de", "del", "la", "las", "los", "y"];
}
