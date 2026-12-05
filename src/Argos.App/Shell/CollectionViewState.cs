using System.Globalization;
using Argos.Core.Collections;
using Argos.Core.Settings;

namespace Argos.App.Shell;

/// <summary>
/// Tamaño de los divisores recordado por colección (tarea 117). Con el ajuste activo lee y
/// escribe en <c>settings.json</c>; si una clave solo existe en el catálogo de versiones
/// anteriores, se usa ese valor hasta que el usuario vuelva a soltar el divisor.
/// </summary>
public sealed class CollectionViewState
{
    private readonly AppServices _services;

    internal CollectionViewState(AppServices services) =>
        _services = services ?? throw new ArgumentNullException(nameof(services));

    /// <summary>Tamaño guardado del divisor, o null si hay que usar el tamaño por defecto.</summary>
    public double? GetDivider(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("La clave del divisor no puede estar vacía.", nameof(key));

        if (!_services.Settings.RememberLayoutPerCollection)
            return null;

        CollectionSession? session = _services.Session;
        if (session is null)
            return null;

        CollectionEntry? entry = _services.SettingsStore.FindCollection(_services.Settings, session.RootPath);
        if (entry?.View?.Dividers.TryGetValue(key, out double stored) == true)
            return stored;

        // Valor de versiones anteriores que todavía vive en el catálogo de la colección.
        string? legacy = _services.TryWithDatabase(s => s.Db.Catalog.GetSetting(key));
        return double.TryParse(legacy, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
            ? value
            : null;
    }

    /// <summary>Guarda el tamaño del divisor de la colección abierta; con el ajuste apagado no hace nada.</summary>
    public void SetDivider(string key, double value)
    {
        if (string.IsNullOrWhiteSpace(key))
            throw new ArgumentException("La clave del divisor no puede estar vacía.", nameof(key));

        if (!_services.Settings.RememberLayoutPerCollection)
            return;

        CollectionSession? session = _services.Session;
        if (session is null)
            return;

        string path = session.RootPath;
        _services.UpdateSettings(s =>
        {
            CollectionEntry? entry = _services.SettingsStore.FindCollection(s, path);
            var dividers = entry?.View?.Dividers is { } existing
                ? new Dictionary<string, double>(existing)
                : new Dictionary<string, double>();
            dividers[key] = value;

            CollectionView view = (entry?.View ?? new CollectionView()) with { Dividers = dividers };
            return _services.SettingsStore.SetCollectionView(s, path, view);
        });
    }
}
