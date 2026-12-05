using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// Revisión estática de las plantillas (tarea 79): el ancho o alto de una columna o fila de rejilla es
/// un `GridLength` (MinWidth y MaxWidth sí son Double); si toma un recurso declarado como `sys:Double`, WPF falla al dibujar con
/// «"32" no es un valor válido para la propiedad Width» y la vista deja de funcionar.
/// </summary>
public class GridLengthResourceTests
{
    private static readonly Regex DoubleResource = new(
        @"<sys:Double\s+x:Key=""(?<key>[^""]+)""", RegexOptions.Compiled);

    private static readonly Regex DefinitionUsingResource = new(
        @"<(?:Column|Row)Definition\b[^>]*?\s(?:Width|Height)=""\{(?:Static|Dynamic)Resource\s+(?<key>[^}\s]+)\s*\}""",
        RegexOptions.Compiled);

    [Fact]
    public void GridDefinitions_NeverUseDoubleResources()
    {
        string[] files = Directory.EnumerateFiles(AppSourceDirectory(), "*.xaml", SearchOption.AllDirectories).ToArray();

        HashSet<string> doubleKeys = files
            .SelectMany(file => DoubleResource.Matches(File.ReadAllText(file)))
            .Select(match => match.Groups["key"].Value)
            .ToHashSet(StringComparer.Ordinal);

        string[] offenders = files
            .SelectMany(file => DefinitionUsingResource.Matches(File.ReadAllText(file))
                .Where(match => doubleKeys.Contains(match.Groups["key"].Value))
                .Select(match => $"{Path.GetFileName(file)}: {match.Groups["key"].Value}"))
            .ToArray();

        Assert.True(doubleKeys.Count > 0, "No se encontró ningún recurso sys:Double; la prueba ya no vigila nada.");
        Assert.True(offenders.Length == 0,
            "Columnas o filas con un recurso Double en lugar de GridLength: " + string.Join(", ", offenders));
    }

    /// <summary>Sube desde la carpeta de salida de las pruebas hasta `src/Argos.App`.</summary>
    private static string AppSourceDirectory()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            string candidate = Path.Combine(directory.FullName, "src", "Argos.App");
            if (Directory.Exists(candidate))
                return candidate;
        }

        throw new DirectoryNotFoundException(
            $"No se encontró src/Argos.App subiendo desde {AppContext.BaseDirectory}; ejecuta las pruebas dentro del repositorio.");
    }
}
