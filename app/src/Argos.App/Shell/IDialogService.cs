using Argos.Core.Collections;

namespace Argos.App.Shell;

/// <summary>
/// Todo lo modal de Argos pasa por aquí, para que los ViewModels se puedan probar sin ventanas.
/// </summary>
public interface IDialogService
{
    /// <summary>Selector de carpeta; devuelve la ruta elegida o null si se cancela.</summary>
    string? PickFolder(string title);

    /// <summary>Selector de fichero para guardar; devuelve la ruta elegida o null si se cancela.</summary>
    string? PickSaveFile(string title, string filter, string defaultName);

    /// <summary>
    /// Selector de fichero existente (p. ej. un ejecutable o una foto); devuelve la ruta o null. Si se
    /// indica <paramref name="initialDirectory"/>, el selector se abre en esa carpeta.
    /// </summary>
    string? PickOpenFile(string title, string filter, string? initialDirectory = null);

    /// <summary>
    /// Diálogo de encuadre de una foto; devuelve el rectángulo normalizado elegido o null si se
    /// cancela. <paramref name="aspect"/> es la proporción ancho/alto del marco,
    /// <paramref name="initial"/> permite reabrir con el encuadre anterior y
    /// <paramref name="title"/>/<paramref name="description"/> adaptan el texto (portada o retrato).
    /// </summary>
    CoverCrop? CropCover(string imagePath, double aspect, CoverCrop? initial = null,
        string? title = null, string? description = null);

    /// <summary>
    /// Diálogo de confirmación con dos botones; <paramref name="danger"/> pinta el principal en rojo
    /// y <paramref name="cancelText"/> cambia el texto del botón que cancela.
    /// </summary>
    bool Confirm(string title, string message, string confirmText = "Aceptar", bool danger = false,
        string cancelText = "Cancelar");

    /// <summary>
    /// Al añadir una colección pregunta si es de negativos (cada subcarpeta, un carrete). Devuelve
    /// null si se cancela el alta; si no, si se marcó la casilla.
    /// </summary>
    bool? AskNegativesCollection(string folderName);

    /// <summary>Diálogo de error con un solo botón.</summary>
    void ShowError(string title, string message);

    /// <summary>Diálogo informativo con un solo botón.</summary>
    void ShowInfo(string title, string message);

    /// <summary>Pide un nombre con autocompletado; devuelve el texto o null si se cancela.</summary>
    string? Prompt(string title, string label, string? initial = null, IReadOnlyList<string>? suggestions = null);

    /// <summary>Aviso no modal de 5 s abajo a la derecha, con una acción opcional (p. ej. «Deshacer»).</summary>
    void Toast(string message, string? actionText = null, Action? action = null);
}
