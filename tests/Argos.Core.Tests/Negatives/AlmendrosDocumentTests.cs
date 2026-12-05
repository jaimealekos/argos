using System.IO;
using System.Text;
using Argos.Core.Negatives;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Negatives;

/// <summary>Tarea 116: el JSON de Almendros se reescribe byte a byte como JSON.stringify(x, null, 1).</summary>
public class AlmendrosDocumentTests
{
    [Fact]
    public void ReadingAndRewritingAnAlmendrosStyleJsonKeepsTheExactBytes()
    {
        using var tmp = new TempDir();
        string source = Path.Combine(tmp.Root, "origen.json");
        string output = Path.Combine(tmp.Root, "salida.json");
        string style = """
            {
             "app": "almendros",
             "version": 2,
             "porVersion": "1.0",
             "actualizado": "2026-11-19T10:00:00.000Z",
             "ajustes": {
              "flujo": "lab"
             },
             "camaras": [
              "Yashica"
             ],
             "camarasMod": {},
             "carretes": [
              {
               "id": "r1",
               "mod": "2026-11-19T10:00:00.000Z",
               "codigo": "Yashica001",
               "camara": "Yashica",
               "notas": "café «comillas» <&>"
              }
             ],
             "papelera": []
            }
            """;
        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        File.WriteAllText(source, style, utf8NoBom);

        AlmendrosDocument.Save(output, AlmendrosDocument.Parse(File.ReadAllBytes(source)));

        byte[] expected = File.ReadAllBytes(source);
        byte[] actual = File.ReadAllBytes(output);
        Assert.Equal(expected, actual);
        Assert.DoesNotContain((byte)'\r', actual);
        Assert.False(actual.Length >= 3 && actual[0] == 0xEF && actual[1] == 0xBB && actual[2] == 0xBF);
    }

    [Fact]
    public void NewIdsUseTheAlmendrosShapeWithoutPassingThroughText()
    {
        string id = AlmendrosDocument.NewId();

        Assert.Matches("^r[0-9a-z]+[0-9a-z]{5}$", id);
    }
}
