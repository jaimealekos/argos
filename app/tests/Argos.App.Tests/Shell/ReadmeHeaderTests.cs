using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// La cabecera del README lleva los textos del código, y sus letreros se pueden insertar en otra
/// página: lienzo común, sin ficheros externos y con nombres propios.
/// </summary>
public class ReadmeHeaderTests
{
    private const double ReadmeScale = 0.08;
    private const double MaxCanvasWidth = 10000;

    [Theory]
    [InlineData("SINOPSIS_PROGRAMA", ProgramInfo.SINOPSIS_PROGRAMA, 80)]
    [InlineData("DESARROLLO_PROGRAMA", ProgramInfo.DESARROLLO_PROGRAMA, 350)]
    public void ReadmeText_IsTheOneInTheCode(string mark, string expected, int maxLength)
    {
        Match match = Regex.Match(ReadFile("README.md"), $@"<!-- {mark} -->([\s\S]*?)<!-- /{mark} -->");

        Assert.True(match.Success, $"Falta {mark} en el README.");
        Assert.Equal(expected, Unformat(match.Groups[1].Value));
        Assert.True(expected.Length <= maxLength, $"{mark} pasa de {maxLength} caracteres.");
    }

    [Theory]
    [InlineData("wordmark.svg")]
    [InlineData("wordmark-dark.svg")]
    public void Wordmark_CanBeInsertedInAnotherPage(string file)
    {
        string svg = ReadFile(Path.Combine("docs", "assets", file));
        XElement root = XDocument.Parse(svg).Root!;

        Match canvas = Regex.Match((string)root.Attribute("viewBox")!, @"^0 -1000 ([\d.]+) 1300$");
        Assert.True(canvas.Success, "El lienzo no es el común.");
        double width = double.Parse(canvas.Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.True(width <= MaxCanvasWidth, "El lienzo es demasiado ancho.");
        Assert.Contains($"src=\"docs/assets/wordmark.svg\" width=\"{Math.Round(width * ReadmeScale)}\"", ReadFile("README.md"));

        Assert.DoesNotMatch(@"<image|<script|@import|href=|url\((?!#argos-)", svg);
        string[] names = Regex.Matches(svg, @"(?:\bclass=""|\bid=""|@keyframes )([\w-]+)")
            .Select(name => name.Groups[1].Value).ToArray();
        Assert.NotEmpty(names);
        Assert.All(names, name => Assert.StartsWith("argos-", name));
        Assert.Contains("prefers-reduced-motion: reduce", svg);
    }

    /// <summary>
    /// Deshace la maquetación del README: cada frase va en su bloque y sin punto final, y el texto
    /// del código las lleva seguidas y con puntos.
    /// </summary>
    private static string Unformat(string html)
    {
        string text = html.Replace("<br/>", "<br>");
        if (text.Contains("<br><br>"))
            text = text.Replace("<br><br>", ". ") + ".";
        return Regex.Replace(text, "<br>|&nbsp;", " ");
    }

    private static string ReadFile(string relativePath)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "README.md")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory.FullName, relativePath));
    }
}
