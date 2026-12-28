using System.Reflection;
using System.Windows.Resources;
using Argos.App.Shell;
using Xunit;

namespace Argos.App.Tests.Shell;

/// <summary>
/// Las letras propias van incrustadas. Si el ensamblado las declara además como ficheros de contenido,
/// WPF las busca en disco junto al ejecutable, no las encuentra y cae a la letra del sistema.
/// </summary>
public class EmbeddedFontsTests
{
    [Fact]
    public void Fonts_AreNotDeclaredAsLooseContentFiles()
    {
        IEnumerable<string> looseFonts = typeof(ProgramInfo).Assembly
            .GetCustomAttributes<AssemblyAssociatedContentFileAttribute>()
            .Select(attribute => attribute.RelativeContentFilePath)
            .Where(path => path.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase));

        Assert.Empty(looseFonts);
    }
}
