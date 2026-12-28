using Argos.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Argos.App.Viewer;

/// <summary>
/// Cara que dibuja el visor: su rectángulo ya rotado a coordenadas de pantalla, el nombre de la
/// persona (si la tiene), la sugerencia con su confianza y la etiqueta que se muestra debajo.
/// </summary>
public partial class FaceBoxViewModel : ObservableObject
{
    /// <summary>Crea la cara a partir de su fila de la base y los nombres ya resueltos.</summary>
    public FaceBoxViewModel(Face face, string? personName, string? suggestedName, int userRotation)
    {
        ArgumentNullException.ThrowIfNull(face);

        FaceId = face.Id;
        PersonName = personName;
        SuggestedName = suggestedName;
        SuggestedScore = face.SuggestedScore;
        State = face.State;
        rect = FaceRotation.ForDisplay(face.Rect, userRotation);
        Label = BuildLabel();
    }

    /// <summary>Identificador de la cara.</summary>
    public long FaceId { get; }

    /// <summary>Rectángulo normalizado en coordenadas de pantalla (rotación de usuario aplicada).</summary>
    [ObservableProperty]
    private NormRect rect;

    /// <summary>Nombre de la persona confirmada, o null.</summary>
    public string? PersonName { get; }

    /// <summary>Nombre sugerido sin confirmar, o null.</summary>
    public string? SuggestedName { get; }

    /// <summary>Confianza de la sugerencia, o null.</summary>
    public double? SuggestedScore { get; }

    /// <summary>Estado de confirmación de la cara.</summary>
    public FaceState State { get; }

    /// <summary>Texto que aparece bajo el rectángulo.</summary>
    public string Label { get; }

    /// <summary>Hay una sugerencia pendiente de confirmar.</summary>
    public bool IsSuggested => State == FaceState.Unconfirmed && !string.IsNullOrEmpty(SuggestedName);

    private string BuildLabel()
    {
        if (State == FaceState.Confirmed && !string.IsNullOrEmpty(PersonName))
            return PersonName!;
        if (IsSuggested)
            return $"¿{SuggestedName}?";
        return "Sin nombre";
    }
}
