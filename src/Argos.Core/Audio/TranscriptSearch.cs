using System.Globalization;
using System.Text;
using Argos.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Argos.Core.Audio;

/// <summary>Un segmento transcrito que contiene la búsqueda.</summary>
public sealed record TranscriptHit(long RecordingId, long PhotoId, int StartMs, int EndMs, string Snippet);

/// <summary>Búsqueda de palabras en lo que dicen las notas de audio, con el índice FTS5.</summary>
public static class TranscriptSearch
{
    /// <summary>Busca en las transcripciones; palabras sueltas en AND y prefijo en la última.</summary>
    public static IReadOnlyList<TranscriptHit> Search(Catalog catalog, string query, int limit)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (limit <= 0)
            return Array.Empty<TranscriptHit>();

        string? match = BuildMatch(query);
        if (match is null)
            return Array.Empty<TranscriptHit>();

        lock (CatalogGate.Lock)
        {
            using SqliteCommand command = catalog.Connection.CreateCommand();
            command.CommandText =
                "SELECT ts.recording_id, r.photo_id, ts.start_ms, ts.end_ms, " +
                "snippet(transcript_fts, 0, '[', ']', '…', 12) " +
                "FROM transcript_fts " +
                "JOIN transcript_segments ts ON ts.rowid = transcript_fts.rowid " +
                "JOIN recordings r ON r.id = ts.recording_id " +
                "WHERE transcript_fts MATCH $query " +
                "ORDER BY r.created_utc DESC, ts.start_ms LIMIT $limit;";
            command.Parameters.AddWithValue("$query", match);
            command.Parameters.AddWithValue("$limit", limit);

            var hits = new List<TranscriptHit>();
            using SqliteDataReader reader = command.ExecuteReader();
            while (reader.Read())
            {
                hits.Add(new TranscriptHit(
                    reader.GetInt64(0),
                    reader.GetInt64(1),
                    reader.GetInt32(2),
                    reader.GetInt32(3),
                    reader.GetString(4)));
            }

            return hits;
        }
    }

    /// <summary>Fragmento SQL para el filtro de fotos que encuentre las que dicen la consulta.</summary>
    public static string? PhotoFilterSql(string query)
    {
        string? match = BuildMatch(query);
        if (match is null)
            return null;

        string escaped = match.Replace("'", "''", StringComparison.Ordinal);
        return "p.id IN (SELECT r.photo_id FROM transcript_fts " +
            "JOIN transcript_segments ts ON ts.rowid = transcript_fts.rowid " +
            "JOIN recordings r ON r.id = ts.recording_id " +
            $"WHERE transcript_fts MATCH '{escaped}')";
    }

    /// <summary>Convierte el texto libre en una consulta FTS5 segura; null si no queda nada.</summary>
    internal static string? BuildMatch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        List<(string Text, bool Phrase)> terms = ParseTerms(query);
        if (terms.Count == 0)
            return null;

        var parts = new List<string>(terms.Count);
        for (var i = 0; i < terms.Count; i++)
        {
            (string text, bool phrase) = terms[i];
            string quoted = "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
            parts.Add(phrase || i < terms.Count - 1 ? quoted : quoted + "*");
        }

        return string.Join(" AND ", parts);
    }

    private static List<(string Text, bool Phrase)> ParseTerms(string query)
    {
        var terms = new List<(string, bool)>();
        var token = new StringBuilder();
        var inQuotes = false;

        foreach (char c in query)
        {
            if (c == '"')
            {
                if (inQuotes)
                    AddPhrase(token, terms);
                else
                    AddUnquoted(token, terms);
                token.Clear();
                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                AddUnquoted(token, terms);
                token.Clear();
                continue;
            }

            token.Append(c);
        }

        if (inQuotes)
            AddPhrase(token, terms);
        else
            AddUnquoted(token, terms);
        return terms;
    }

    private static void AddUnquoted(StringBuilder token, List<(string, bool)> terms)
    {
        var word = new StringBuilder();
        foreach (char c in token.ToString())
        {
            if (IsWord(c))
            {
                word.Append(c);
                continue;
            }

            if (word.Length > 0)
            {
                terms.Add((word.ToString(), false));
                word.Clear();
            }
        }

        if (word.Length > 0)
            terms.Add((word.ToString(), false));
    }

    private static void AddPhrase(StringBuilder token, List<(string, bool)> terms)
    {
        var phrase = new StringBuilder();
        foreach (char c in token.ToString())
        {
            if (IsWord(c))
            {
                phrase.Append(c);
            }
            else if (phrase.Length > 0 && phrase[^1] != ' ')
            {
                phrase.Append(' ');
            }
        }

        string text = phrase.ToString().Trim();
        if (text.Length > 0)
            terms.Add((text, true));
    }

    private static bool IsWord(char c) =>
        char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;

}
