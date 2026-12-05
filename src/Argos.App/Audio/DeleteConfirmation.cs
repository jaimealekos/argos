using Argos.App.Shell;

namespace Argos.App.Audio;

/// <summary>
/// Confirmación escrita antes de borrar notas (tarea 152): primero un diálogo con el botón en rojo
/// y después la palabra <see cref="Word"/>. Sin la palabra no se borra nada.
/// </summary>
public static class DeleteConfirmation
{
    /// <summary>Palabra que hay que escribir para confirmar el borrado.</summary>
    public const string Word = "SI";

    /// <summary>
    /// Pregunta y confirma el borrado de una nota o de varias. Devuelve true solo si el usuario
    /// acepta y escribe la palabra de confirmación; si no, deja un aviso y devuelve false.
    /// </summary>
    /// <param name="dialogs">Diálogos de la aplicación.</param>
    /// <param name="title">Título de la nota cuando se borra una sola; null si son varias.</param>
    /// <param name="count">Número de notas que se van a borrar.</param>
    public static bool Confirm(IDialogService dialogs, string? title, int count)
    {
        ArgumentNullException.ThrowIfNull(dialogs);
        if (count <= 0)
            return false;

        string message = count == 1
            ? $"¿Borrar la nota «{title}»?"
            : $"¿Borrar las {count} notas seleccionadas?";
        if (!dialogs.Confirm("Borrar nota", message, "Borrar", danger: true))
            return false;

        string? written = dialogs.Prompt("Confirmar el borrado", $"Escribe {Word} para confirmar el borrado");
        if (IsConfirmation(written))
            return true;

        dialogs.Toast("Borrado cancelado.");
        return false;
    }

    /// <summary>True si el texto escrito, sin espacios a los lados, es «SI» o «SÍ» sin distinguir mayúsculas.</summary>
    public static bool IsConfirmation(string? text)
    {
        string value = (text ?? string.Empty).Trim();
        return value.Equals(Word, StringComparison.OrdinalIgnoreCase)
            || value.Equals("SÍ", StringComparison.OrdinalIgnoreCase);
    }
}
