using System.Collections.ObjectModel;
using System.Windows;
using Argos.Core.Settings;
using Microsoft.Win32;

namespace Argos.App.Common;

/// <summary>
/// Aplica el tema: sustituye el diccionario de colores en caliente y fija
/// <see cref="Application.ThemeMode"/> para los controles Fluent de serie.
/// </summary>
public static class ThemeManager
{
    private const string LightDictionary = "Theme/Colors.Light.xaml";
    private const string DarkDictionary = "Theme/Colors.Dark.xaml";
    private const string HighContrastDictionary = "Theme/Colors.HighContrast.xaml";

    private static bool _watching;
    private static Application? _watchedApplication;
    private static ThemeChoice _watchedChoice = ThemeChoice.System;

    /// <summary>El tema aplicado cambió: por elección o porque lo cambió Windows.</summary>
    public static event EventHandler? Changed;

    /// <summary>Aplica el tema elegido; «Según Windows» lee la preferencia del sistema.</summary>
    public static void Apply(Application application, ThemeChoice choice)
    {
        if (application is null)
            throw new ArgumentNullException(nameof(application));

        Collection<ResourceDictionary> dictionaries = application.Resources.MergedDictionaries;

        // Alto contraste de Windows: los estilos propios siguen leyendo Argos.Brush.*, así que
        // se cargan los mismos roles con SystemColors en vez de dejar las claves sin resolver.
        if (SystemParameters.HighContrast)
        {
            ReplaceColorsDictionary(dictionaries, HighContrastDictionary);
            application.ThemeMode = ThemeMode.System;
            Watch(application, choice);
            Changed?.Invoke(null, EventArgs.Empty);
            return;
        }

        bool dark = choice switch
        {
            ThemeChoice.Dark => true,
            ThemeChoice.Light => false,
            _ => SystemPrefersDark(),
        };

        ReplaceColorsDictionary(dictionaries, dark ? DarkDictionary : LightDictionary);
        application.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
        Watch(application, choice);
        Changed?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Indica si Windows está configurado en tema oscuro para aplicaciones.</summary>
    public static bool SystemPrefersDark()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    private static void Watch(Application application, ThemeChoice choice)
    {
        _watchedApplication = application;
        _watchedChoice = choice;

        if (_watching)
            return;

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _watching = true;
    }

    private static void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // Solo «Según Windows» sigue al sistema; un tema fijo no cambia solo.
        if (_watchedApplication is null || _watchedChoice != ThemeChoice.System)
            return;

        _watchedApplication.Dispatcher.Invoke(() => Apply(_watchedApplication, ThemeChoice.System));
    }

    /// <summary>
    /// Deja un único diccionario de colores, sea cual sea el tema anterior. WPF inserta su
    /// diccionario Fluent al principio al cambiar <see cref="Application.ThemeMode"/>, así que
    /// no basta con mirar el índice 0.
    /// </summary>
    private static void ReplaceColorsDictionary(Collection<ResourceDictionary> dictionaries, string source)
    {
        for (int i = dictionaries.Count - 1; i >= 0; i--)
        {
            if (IsColorsDictionary(dictionaries[i]))
                dictionaries.RemoveAt(i);
        }

        dictionaries.Insert(0, new ResourceDictionary
        {
            // URI absoluta al ensamblado Argos: resuelve igual desde la app y desde las pruebas.
            Source = new Uri($"pack://application:,,,/Argos;component/{source}", UriKind.Absolute),
        });
    }

    /// <summary>
    /// Solo los diccionarios de tema (claro, oscuro, alto contraste). Colors.Shared.xaml lleva
    /// los pinceles comunes a todos los temas y no se quita nunca.
    /// </summary>
    private static bool IsColorsDictionary(ResourceDictionary dictionary)
    {
        string? source = dictionary.Source?.OriginalString;
        return source is not null
            && (source.EndsWith(LightDictionary, StringComparison.OrdinalIgnoreCase)
                || source.EndsWith(DarkDictionary, StringComparison.OrdinalIgnoreCase)
                || source.EndsWith(HighContrastDictionary, StringComparison.OrdinalIgnoreCase));
    }
}
