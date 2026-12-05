using System.Windows;
using System.Windows.Media;
using Argos.App.Common;
using Argos.Core.Settings;
using Xunit;

#pragma warning disable WPF0001

namespace Argos.App.VisualTests;

/// <summary>
/// Tarea 108: al aplicar un tema, ThemeManager quitaba también Colors.Shared.xaml y la ventana
/// de foto de portada fallaba con «Recurso Argos.Brush.Viewer.Veil.Dark no encontrado».
/// </summary>
[Collection(VisualTestCollection.Name)]
public class Tarea108ThemeSharedColorsTests
{
    private readonly VisualTestHost _host;

    /// <summary>Recibe el hilo STA compartido de la colección.</summary>
    public Tarea108ThemeSharedColorsTests(VisualTestHost host) => _host = host;

    /// <summary>Con cualquier tema, los pinceles comunes siguen disponibles y hay una sola paleta.</summary>
    [Theory]
    [InlineData(ThemeChoice.Dark)]
    [InlineData(ThemeChoice.Light)]
    public void Apply_KeepsSharedColorsDictionary(ThemeChoice choice)
    {
        _host.Run(() =>
        {
            var dictionaries = _host.App.Resources.MergedDictionaries;
            List<ResourceDictionary> original = dictionaries.ToList();
            ThemeMode originalMode = _host.App.ThemeMode;
            try
            {
                ThemeManager.Apply(_host.App, choice);

                Assert.IsAssignableFrom<Brush>(_host.App.TryFindResource("Argos.Brush.Viewer.Veil.Dark"));
                Assert.IsAssignableFrom<Brush>(_host.App.TryFindResource("Argos.Brush.Overlay.Ring"));
                Assert.Single(dictionaries, d => IsPalette(d.Source?.OriginalString));
            }
            finally
            {
                dictionaries.Clear();
                foreach (ResourceDictionary dictionary in original)
                    dictionaries.Add(dictionary);
                _host.App.ThemeMode = originalMode;
            }
        });
    }

    private static bool IsPalette(string? source) =>
        source is not null
        && (source.EndsWith("Colors.Dark.xaml", StringComparison.Ordinal)
            || source.EndsWith("Colors.Light.xaml", StringComparison.Ordinal)
            || source.EndsWith("Colors.HighContrast.xaml", StringComparison.Ordinal));
}
