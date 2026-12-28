using System.Windows.Media.Imaging;
using Argos.Core.Faces;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Faces;

/// <summary>
/// Grupo de la mesa de agrupación: una sugerencia por persona, un grupo sin nombre o las
/// caras sueltas. Lleva el recorte de portada para la lista de la izquierda.
/// </summary>
public sealed partial class BoardGroupItem : ObservableObject
{
    internal BoardGroupItem(BoardGroup group, BitmapSource? preview)
    {
        Key = group.Key;
        Kind = group.Kind;
        PersonId = group.PersonId;
        Title = BuildTitle(group);
        Count = group.Faces.Count;
        Preview = preview;
    }

    /// <summary>Clave del grupo en la mesa («sug:3», «cluster:12», «loose»).</summary>
    public string Key { get; }

    /// <summary>Tipo de grupo: sugerencia, sin nombre o sueltas.</summary>
    public BoardGroupKind Kind { get; }

    /// <summary>Persona sugerida, si el grupo es una sugerencia.</summary>
    public long? PersonId { get; }

    /// <summary>Título legible: «¿Carlos?», «Grupo de 34 caras» o «Caras sueltas».</summary>
    public string Title { get; }

    /// <summary>Número de caras del grupo.</summary>
    public int Count { get; }

    /// <summary>Recorte de portada (primera cara), o null.</summary>
    public BitmapSource? Preview { get; }

    private static string BuildTitle(BoardGroup group) => group.Kind switch
    {
        BoardGroupKind.Suggestion => $"¿{group.Title}?",
        BoardGroupKind.Loose => "Caras sueltas",
        _ => group.Title,
    };
}
