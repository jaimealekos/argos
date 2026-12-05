using System;
using System.Linq;
using Argos.Core.Audio;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Audio;

/// <summary>Tarea 129: búsqueda FTS5 en lo que dicen las notas.</summary>
public class TranscriptSearchTests
{
    [Fact]
    public void AccentsAndCaseAreIgnored()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long id = Seed(session, "habla la Abuéla");

        var hits = TranscriptSearch.Search(session.Db.Catalog, "abuela", 10);

        TranscriptHit hit = Assert.Single(hits);
        Assert.Equal(id, hit.RecordingId);
        Assert.Contains("[", hit.Snippet);
        Assert.Contains("]", hit.Snippet);
    }

    [Fact]
    public void TheLastWordIsAPrefix()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        Seed(session, "La boda de los tíos");

        var hits = TranscriptSearch.Search(session.Db.Catalog, "boda ti", 10);

        Assert.Single(hits);
    }

    [Fact]
    public void QuotedTextIsAnExactPhrase()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        Seed(session, "Esta es la casa del pueblo de la abuela");

        Assert.Single(TranscriptSearch.Search(session.Db.Catalog, "\"casa del pueblo\"", 10));
        Assert.Empty(TranscriptSearch.Search(session.Db.Catalog, "\"pueblo casa\"", 10));
    }

    [Theory]
    [InlineData("boda \"(tíos)\" :-*")]
    [InlineData("!!!")]
    [InlineData("")]
    public void StrangeCharactersDoNotBreakTheQuery(string query)
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        Seed(session, "La boda de los tíos");

        _ = TranscriptSearch.Search(session.Db.Catalog, query, 10);
    }

    [Fact]
    public void TermsAreQuotedAndOperatorsAreLiteralWords()
    {
        Assert.Equal("\"boda\" AND \"ti\"*", TranscriptSearch.BuildMatch("boda ti"));
        Assert.Equal("\"boda\" AND \"OR\" AND \"tíos\"*", TranscriptSearch.BuildMatch("boda OR tíos"));
        Assert.Equal("\"boda\" AND \"NOT\" AND \"tíos\"*", TranscriptSearch.BuildMatch("boda NOT tíos"));
        Assert.Equal("\"casa del pueblo\"", TranscriptSearch.BuildMatch("\"casa del pueblo\""));
    }

    [Fact]
    public void ORAndNotAreNotOperatorsInTheQuery()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        Seed(session, "La boda de los tíos");

        Assert.Empty(TranscriptSearch.Search(session.Db.Catalog, "boda OR fiesta", 10));
        Assert.Empty(TranscriptSearch.Search(session.Db.Catalog, "boda NOT fiesta", 10));
    }

    [Fact]
    public void HyphensSplitWordsAndPhrasesKeepTheirMeaning()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        Seed(session, "tío abuelo en la casa del pueblo");

        Assert.Single(TranscriptSearch.Search(session.Db.Catalog, "tío-abuelo", 10));
        Assert.Equal("\"tío\" AND \"abuelo\"*", TranscriptSearch.BuildMatch("tío-abuelo"));
        Assert.Single(TranscriptSearch.Search(session.Db.Catalog, "\"tío-abuelo\"", 10));
    }

    [Fact]
    public void PhotoFilterSqlFitsThePhotoFilter()
    {
        Assert.Null(TranscriptSearch.PhotoFilterSql("   "));
        string? fragment = TranscriptSearch.PhotoFilterSql("boda ti");
        Assert.NotNull(fragment);
        Assert.Contains("transcript_fts", fragment);
        Assert.Contains("p.id IN", fragment);
        Assert.Contains("MATCH", fragment);
    }

    [Fact]
    public void LimitIsRespected()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        for (var i = 0; i < 3; i++)
            Seed(session, "la abuela", createdUtc: i);

        Assert.Single(TranscriptSearch.Search(session.Db.Catalog, "abuela", 1));
        Assert.Empty(TranscriptSearch.Search(session.Db.Catalog, "abuela", 0));
    }

    private static long Seed(CollectionSession session, string text, long createdUtc = 1)
    {
        long folderId = session.Db.Catalog.EnsureFolder("A");
        long photoId = session.Db.Catalog.InsertPhoto(Samples.Photo(folderId, $"A/{createdUtc}.jpg"));
        long id = session.Db.Catalog.InsertNewRecording(new Recording(0, photoId, $"{createdUtc}.mp3", 5000,
            createdUtc, TranscriptState: TranscriptState.Done, TranscriptText: text));
        session.Db.Catalog.ReplaceTranscriptSegments(id,
            new[] { new TranscriptSegment(0, 5000, text) });
        return id;
    }
}
