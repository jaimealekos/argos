using Argos.App.Shell;

namespace Argos.App.Common;

/// <summary>
/// Preferencia compartida entre el visor y la vista previa para mostrar u ocultar los rectángulos
/// de cara (tarea 30): una sola clave del catálogo y un aviso para que ambos vayan a la par.
/// </summary>
public sealed class ShowFacesPreference
{
    /// <summary>Clave del catálogo donde persiste el estado.</summary>
    public const string Key = "viewer.show_faces";

    private readonly AppServices _services;

    /// <summary>Crea la preferencia sobre el estado compartido de la aplicación.</summary>
    public ShowFacesPreference(AppServices services) =>
        _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>Se dispara cuando el visor o la vista previa cambian el estado.</summary>
    public event EventHandler<bool>? Changed;

    /// <summary>Lee el estado guardado; false si falta o no está activo.</summary>
    public bool Read() =>
        _services.TryWithDatabase(session => session.Db.Catalog.GetSetting(Key) == "1");

    /// <summary>Guarda el estado (si la colección no es de solo lectura) y avisa a quien lo escuche.</summary>
    public void Persist(bool value)
    {
        if (_services.Session is { ReadOnly: false })
            _services.TryWithDatabase(session => session.Db.Catalog.SetSetting(Key, value ? "1" : "0"));

        Changed?.Invoke(this, value);
    }
}
