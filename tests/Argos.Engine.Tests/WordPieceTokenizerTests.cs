using System.IO;
using Argos.Engine.Clip;
using Xunit;

namespace Argos.Engine.Tests;

public class WordPieceTokenizerTests
{
    private const string TokenizerJson = """
        {
          "version": "1.0",
          "truncation": { "direction": "Right", "max_length": 8, "strategy": "LongestFirst", "stride": 0 },
          "added_tokens": [
            { "id": 0, "content": "[PAD]", "special": true },
            { "id": 100, "content": "[UNK]", "special": true },
            { "id": 101, "content": "[CLS]", "special": true },
            { "id": 102, "content": "[SEP]", "special": true }
          ],
          "normalizer": { "type": "BertNormalizer", "clean_text": true, "handle_chinese_chars": true, "strip_accents": null, "lowercase": false },
          "pre_tokenizer": { "type": "BertPreTokenizer" },
          "post_processor": { "type": "TemplateProcessing",
            "single": [
              { "SpecialToken": { "id": "[CLS]", "type_id": 0 } },
              { "Sequence": { "id": "A", "type_id": 0 } },
              { "SpecialToken": { "id": "[SEP]", "type_id": 0 } }
            ] },
          "decoder": { "type": "WordPiece", "prefix": "##", "cleanup": true },
          "model": {
            "type": "WordPiece",
            "unk_token": "[UNK]",
            "continuing_subword_prefix": "##",
            "max_input_chars_per_word": 100,
            "vocab": {
              "[PAD]": 0, "[UNK]": 100, "[CLS]": 101, "[SEP]": 102,
              "Niño": 500, "##s": 501, "en": 502, "la": 503, "playa": 504, ".": 505,
              "hola": 506, "mundo": 507
            }
          }
        }
        """;

    [Fact]
    public void SeparaSubpalabrasPuntuacionYAnadeEspeciales()
    {
        var tokenizer = WordPieceTokenizer.FromJson(TokenizerJson);

        var tokens = tokenizer.EncodeTokens("Niños en la playa.");
        var ids = tokenizer.Encode("Niños en la playa.");

        Assert.Equal(["[CLS]", "Niño", "##s", "en", "la", "playa", ".", "[SEP]"], tokens);
        Assert.Equal([101, 500, 501, 502, 503, 504, 505, 102], ids);
    }

    [Fact]
    public void TruncaALaLongitudMaximaConservandoEspeciales()
    {
        var tokenizer = WordPieceTokenizer.FromJson(TokenizerJson);

        var tokens = tokenizer.EncodeTokens("Niños en la playa.", maxTokens: 5);

        Assert.Equal(["[CLS]", "Niño", "##s", "en", "[SEP]"], tokens);
    }

    [Fact]
    public void PalabraDesconocidaSeConvierteEnUnk()
    {
        var tokenizer = WordPieceTokenizer.FromJson(TokenizerJson);

        var ids = tokenizer.Encode("zzz");

        Assert.Equal([101, 100, 102], ids);
    }

    [Fact]
    public void LosSaltosDeLineaSeConviertenEnEspacio()
    {
        var tokenizer = WordPieceTokenizer.FromJson(TokenizerJson);

        var tokens = tokenizer.EncodeTokens("hola\nmundo");

        Assert.Equal(["[CLS]", "hola", "mundo", "[SEP]"], tokens);
    }

    [Fact]
    public void LeeUnTokenizerJsonDesdeFichero()
    {
        var path = Path.Combine(Path.GetTempPath(), $"argos-tokenizer-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, TokenizerJson);
        try
        {
            var tokenizer = new WordPieceTokenizer(path);

            Assert.Equal([101, 500, 501, 502, 102], tokenizer.Encode("Niños en", maxTokens: 5));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
