using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Argos.Engine.Clip;

/// <summary>
/// Tokenizador WordPiece leído de un <c>tokenizer.json</c>. Reproduce el modelo
/// <c>distilbert-base-multilingual-cased</c>: sin minúsculas, sin quitar tildes,
/// separa puntuación y caracteres CJK, prefijo de continuación <c>##</c> y <c>[UNK]</c>.
/// </summary>
public sealed class WordPieceTokenizer
{
    private readonly Dictionary<string, int> _vocab;
    private readonly List<(string Name, int Id)> _addedTokens;
    private readonly string _unknownToken;
    private readonly string _prefix;
    private readonly int _maxCharsPerWord;
    private readonly bool _cleanText;
    private readonly bool _handleChineseChars;
    private readonly bool _lowercase;
    private readonly bool _stripAccents;
    private readonly int _maxLength;
    private readonly string _clsToken;
    private readonly string _sepToken;

    public WordPieceTokenizer(string path)
        : this(Parse(File.ReadAllText(path)))
    {
    }

    private WordPieceTokenizer(Parsed parsed)
    {
        _vocab = parsed.Vocab;
        _addedTokens = parsed.AddedTokens;
        _unknownToken = parsed.UnknownToken;
        _prefix = parsed.Prefix;
        _maxCharsPerWord = parsed.MaxCharsPerWord;
        _cleanText = parsed.CleanText;
        _handleChineseChars = parsed.HandleChineseChars;
        _lowercase = parsed.Lowercase;
        _stripAccents = parsed.StripAccents;
        _maxLength = parsed.MaxLength;
        _clsToken = parsed.ClsToken;
        _sepToken = parsed.SepToken;
    }

    /// <summary>Longitud máxima de la secuencia (tokens especiales incluidos) declarada en el fichero.</summary>
    public int MaxLength => _maxLength;

    /// <summary>Construye el tokenizador a partir del contenido de un <c>tokenizer.json</c>.</summary>
    internal static WordPieceTokenizer FromJson(string json) => new(Parse(json));

    private static Parsed Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var model = root.GetProperty("model");
        var vocab = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in model.GetProperty("vocab").EnumerateObject())
        {
            vocab[entry.Name] = entry.Value.GetInt32();
        }

        var prefix = model.TryGetProperty("continuing_subword_prefix", out var prefixProperty) ? prefixProperty.GetString()! : "##";
        var unknownToken = model.TryGetProperty("unk_token", out var unknown) ? unknown.GetString()! : "[UNK]";
        var maxCharsPerWord = model.TryGetProperty("max_input_chars_per_word", out var maxChars) ? maxChars.GetInt32() : 100;

        var addedTokens = new List<(string Name, int Id)>();
        if (root.TryGetProperty("added_tokens", out var added) && added.ValueKind == JsonValueKind.Array)
        {
            foreach (var token in added.EnumerateArray())
            {
                addedTokens.Add((token.GetProperty("content").GetString()!, token.GetProperty("id").GetInt32()));
            }
        }

        var cleanText = true;
        var handleChineseChars = true;
        var lowercase = false;
        var stripAccents = false;
        if (root.TryGetProperty("normalizer", out var normalizer) && normalizer.ValueKind == JsonValueKind.Object)
        {
            cleanText = !normalizer.TryGetProperty("clean_text", out var clean) || clean.GetBoolean();
            handleChineseChars = !normalizer.TryGetProperty("handle_chinese_chars", out var chinese) || chinese.GetBoolean();
            lowercase = normalizer.TryGetProperty("lowercase", out var lower) && lower.GetBoolean();
            stripAccents = normalizer.TryGetProperty("strip_accents", out var strip)
                ? strip.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    _ => lowercase,
                }
                : lowercase;
        }

        var clsToken = "[CLS]";
        var sepToken = "[SEP]";
        if (root.TryGetProperty("post_processor", out var post) &&
            post.TryGetProperty("single", out var single) && single.ValueKind == JsonValueKind.Array)
        {
            var specials = single.EnumerateArray()
                .Where(step => step.TryGetProperty("SpecialToken", out _))
                .Select(step => step.GetProperty("SpecialToken").GetProperty("id").GetString()!)
                .ToArray();
            if (specials.Length >= 2)
            {
                clsToken = specials[0];
                sepToken = specials[^1];
            }
        }

        var maxLength = int.MaxValue;
        if (root.TryGetProperty("truncation", out var truncation) && truncation.ValueKind == JsonValueKind.Object &&
            truncation.TryGetProperty("max_length", out var maxLengthProperty) && maxLengthProperty.ValueKind == JsonValueKind.Number)
        {
            maxLength = maxLengthProperty.GetInt32();
        }

        return new Parsed(
            vocab,
            addedTokens,
            unknownToken,
            prefix,
            maxCharsPerWord,
            cleanText,
            handleChineseChars,
            lowercase,
            stripAccents,
            maxLength,
            clsToken,
            sepToken);
    }

    private sealed record Parsed(
        Dictionary<string, int> Vocab,
        List<(string Name, int Id)> AddedTokens,
        string UnknownToken,
        string Prefix,
        int MaxCharsPerWord,
        bool CleanText,
        bool HandleChineseChars,
        bool Lowercase,
        bool StripAccents,
        int MaxLength,
        string ClsToken,
        string SepToken);

    /// <summary>Tokens completos (con <c>[CLS]</c>/<c>[SEP]</c>) del texto, truncados a <paramref name="maxTokens"/>.</summary>
    public string[] EncodeTokens(string text, int? maxTokens = null)
    {
        var pieces = WordPiece(Normalize(text));
        var limit = maxTokens ?? _maxLength;
        var available = Math.Max(0, limit - 2);
        if (pieces.Count > available)
        {
            pieces = pieces.GetRange(0, available);
        }

        var tokens = new List<string>(pieces.Count + 2) { _clsToken };
        tokens.AddRange(pieces);
        tokens.Add(_sepToken);
        return tokens.ToArray();
    }

    /// <summary>Ids completos (con <c>[CLS]</c>/<c>[SEP]</c>) del texto, truncados a <paramref name="maxTokens"/>.</summary>
    public int[] Encode(string text, int? maxTokens = null)
        => EncodeTokens(text, maxTokens).Select(IdOf).ToArray();

    private int IdOf(string token)
    {
        if (_vocab.TryGetValue(token, out var id))
        {
            return id;
        }

        foreach (var (name, addedId) in _addedTokens)
        {
            if (name == token)
            {
                return addedId;
            }
        }

        return _vocab.TryGetValue(_unknownToken, out var unknown) ? unknown : 0;
    }

    private List<string> WordPiece(string text)
    {
        var result = new List<string>();
        foreach (var token in PreTokenize(text))
        {
            if (token.Length > _maxCharsPerWord)
            {
                result.Add(_unknownToken);
                continue;
            }

            var subTokens = new List<string>();
            var start = 0;
            var failed = false;
            while (start < token.Length)
            {
                var end = token.Length;
                string? current = null;
                while (start < end)
                {
                    var candidate = (start > 0 ? _prefix : string.Empty) + token[start..end];
                    if (_vocab.ContainsKey(candidate))
                    {
                        current = candidate;
                        break;
                    }

                    end--;
                }

                if (current is null)
                {
                    failed = true;
                    break;
                }

                subTokens.Add(current);
                start = end;
            }

            if (failed)
            {
                result.Add(_unknownToken);
            }
            else
            {
                result.AddRange(subTokens);
            }
        }

        return result;
    }

    private string Normalize(string text)
    {
        if (_cleanText)
        {
            text = CleanText(text);
        }

        if (_handleChineseChars)
        {
            text = AddSpacesAroundChinese(text);
        }

        if (_lowercase)
        {
            text = text.ToLowerInvariant();
        }

        if (_stripAccents)
        {
            text = StripAccents(text);
        }

        return text;
    }

    private static string CleanText(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                builder.Append(' ');
                continue;
            }

            if (c is '\0' or '\uFFFD' || char.IsControl(c))
            {
                continue;
            }

            builder.Append(c);
        }

        return builder.ToString();
    }

    private static string AddSpacesAroundChinese(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsChinese(rune))
            {
                builder.Append(' ').Append(rune.ToString()).Append(' ');
            }
            else
            {
                builder.Append(rune.ToString());
            }
        }

        return builder.ToString();
    }

    private static string StripAccents(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static List<string> PreTokenize(string text)
    {
        var result = new List<string>();
        foreach (var token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            var current = new StringBuilder();
            foreach (var c in token)
            {
                if (IsPunctuation(c))
                {
                    if (current.Length > 0)
                    {
                        result.Add(current.ToString());
                        current.Clear();
                    }

                    result.Add(c.ToString());
                }
                else
                {
                    current.Append(c);
                }
            }

            if (current.Length > 0)
            {
                result.Add(current.ToString());
            }
        }

        return result;
    }

    private static bool IsPunctuation(char c)
    {
        if ((c >= 33 && c <= 47) || (c >= 58 && c <= 64) || (c >= 91 && c <= 96) || (c >= 123 && c <= 126))
        {
            return true;
        }

        var category = CharUnicodeInfo.GetUnicodeCategory(c);
        return category is UnicodeCategory.ConnectorPunctuation
            or UnicodeCategory.DashPunctuation
            or UnicodeCategory.OpenPunctuation
            or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.InitialQuotePunctuation
            or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.OtherPunctuation;
    }

    private static bool IsChinese(Rune rune)
    {
        var value = rune.Value;
        return (value >= 0x4E00 && value <= 0x9FFF) || (value >= 0x3400 && value <= 0x4DBF) ||
               (value >= 0xF900 && value <= 0xFAFF) || (value >= 0x20000 && value <= 0x2A6DF) ||
               (value >= 0x2A700 && value <= 0x2B73F) || (value >= 0x2B740 && value <= 0x2B81F) ||
               (value >= 0x2B820 && value <= 0x2CEAF) || (value >= 0x2F800 && value <= 0x2FA1F);
    }
}
