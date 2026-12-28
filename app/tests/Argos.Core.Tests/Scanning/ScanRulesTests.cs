using Argos.Core.Scanning;
using Xunit;

namespace Argos.Core.Tests.Scanning;

public class ScanRulesTests
{
    [Theory]
    [InlineData("_argos", true)]
    [InlineData("_digikam_sqlite", true)]
    [InlineData(".dtrash", true)]
    [InlineData(".oculta", true)]
    [InlineData("A", false)]
    [InlineData("fotos", false)]
    public void IsIgnoredFolderSkipsUnderscoreAndDotPrefixes(string name, bool expected)
    {
        var rules = new ScanRules(Array.Empty<string>());

        Assert.Equal(expected, rules.IsIgnoredFolder(name));
    }

    [Fact]
    public void IsIgnoredFolderMatchesConfiguredNamesWithoutCase()
    {
        var rules = new ScanRules(new[] { "raw", "@eaDir" });

        Assert.True(rules.IsIgnoredFolder("RAW"));
        Assert.True(rules.IsIgnoredFolder("@eadir"));
        Assert.False(rules.IsIgnoredFolder("fotos"));
    }

    [Theory]
    [InlineData("foto.jpg", true)]
    [InlineData("foto.JPG", true)]
    [InlineData("negativo.cr2", true)]
    [InlineData(".oculta.jpg", false)]
    [InlineData("Thumbs.db", false)]
    [InlineData("notas.txt", false)]
    [InlineData("sin_extension", false)]
    public void IsCandidateFileAcceptsVisibleImages(string name, bool expected)
    {
        var rules = new ScanRules(Array.Empty<string>());

        Assert.Equal(expected, rules.IsCandidateFile(name));
    }

    [Fact]
    public void FromCatalogReadsSemicolonSeparatedSetting()
    {
        using var tmp = ScanTempDir.Create();
        tmp.Session.Db.Catalog.SetSetting("ignored_folder_names", "raw; @eaDir ;");

        ScanRules rules = ScanRules.FromCatalog(tmp.Session.Db.Catalog);

        Assert.True(rules.IsIgnoredFolder("RAW"));
        Assert.True(rules.IsIgnoredFolder("@eaDir"));
        Assert.False(rules.IsIgnoredFolder("fotos"));
    }
}
