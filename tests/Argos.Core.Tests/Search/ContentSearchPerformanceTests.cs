using System.Diagnostics;
using Argos.Core.Collections;
using Argos.Core.Search;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Search;

public class ContentSearchPerformanceTests
{
    private const int VectorCount = 20_000;
    private const int BudgetMs = 50;

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SearchesTwentyThousandVectorsWithinBudget()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var random = new Random(2024);
        SearchData.SeedImageVectors(session, VectorCount, _ => SearchData.RandomUnit(random));

        float[] query = SearchData.Basis(0);
        var engine = new FakeSearchEngine(_ => query);
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { MinZScore = double.NegativeInfinity, MaxResults = 300 });

        await search.SearchAsync("playa", TestToken); // primera carga: no se mide

        var stopwatch = Stopwatch.StartNew();
        var hits = await search.SearchAsync("playa", TestToken);
        stopwatch.Stop();

        Assert.Equal(300, hits.Count);
        Assert.True(stopwatch.ElapsedMilliseconds < BudgetMs,
            $"La búsqueda tardó {stopwatch.ElapsedMilliseconds} ms (presupuesto {BudgetMs} ms).");
    }
}
