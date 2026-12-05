using System.Numerics.Tensors;
using Argos.Core.Collections;
using Argos.Core.Engine;
using Argos.Core.Search;
using Argos.Core.Storage;
using Argos.Core.Tests.Storage;
using Xunit;

namespace Argos.Core.Tests.Search;

public class ContentSearchTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    // --- Criterio 1: con motor fake, "playa" devuelve las dos playas primero ---

    [Fact]
    public async Task SearchReturnsTheTwoPlayasFirst()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long playa1 = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        long playa2 = SearchData.AddImage(session, "playa_2.jpg", SearchData.Correlated(0, 1, 0.95));
        SearchData.AddImage(session, "coche_1.jpg", SearchData.Basis(1));

        var engine = new FakeSearchEngine(text => text == "playa" ? SearchData.Basis(0) : SearchData.Basis(1));
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { MinZScore = double.NegativeInfinity, MaxResults = 2 });

        var hits = await search.SearchAsync("playa", TestToken);

        Assert.Equal(new[] { playa1, playa2 }, hits.Select(hit => hit.PhotoId).ToArray());
    }

    // --- Tarea 153: la carga lee el catálogo con su cerrojo, el mismo con el que se cierra ---
    [Fact]
    public async Task LoadWaitsForTheCatalogGateBeforeReadingTheDatabase()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long playa = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { MinZScore = double.NegativeInfinity, MaxResults = 1 });

        Task<IReadOnlyList<long>> pending;
        using (var held = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        {
            var holder = Task.Run(() =>
            {
                lock (CatalogGate.Lock)
                {
                    held.Set();
                    release.Wait(TestToken);
                }
            }, TestToken);
            held.Wait(TestToken);

            pending = Task.Run(async () =>
                (IReadOnlyList<long>)(await search.SearchAsync("playa", TestToken)).Select(hit => hit.PhotoId).ToArray(), TestToken);
            Task first = await Task.WhenAny(pending, Task.Delay(TimeSpan.FromMilliseconds(500), TestToken));
            Assert.NotSame(pending, first);

            release.Set();
            await holder;
        }

        Assert.Equal(new[] { playa }, await pending);
    }

    // --- Criterio 2: consulta vacía o de espacios → vacío sin llamar al motor ---

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task EmptyQueryReturnsEmptyWithoutTouchingTheEngine(string query)
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var engine = new FakeSearchEngine(_ => throw new InvalidOperationException("no debe llamarse al motor"));
        var search = new ContentSearch(session, engine.CreateClient());

        var hits = await search.SearchAsync(query, TestToken);

        Assert.Empty(hits);
        Assert.Equal(0, engine.Launches);
    }

    // --- Criterio 3: corte por puntuación típica (z) ---

    [Fact]
    public async Task ZScoreCutoffKeepsRowsAtOrAboveTheThresholdAndDropsTheRest()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long high = SearchData.AddImage(session, "objetivo.jpg", SearchData.Basis(0));
        SearchData.AddImage(session, "otra_1.jpg", SearchData.Basis(1));
        SearchData.AddImage(session, "otra_2.jpg", SearchData.Basis(2));
        SearchData.AddImage(session, "otra_3.jpg", SearchData.Basis(3));
        SearchData.AddImage(session, "otra_4.jpg", SearchData.Basis(4));

        // El banco es ortogonal a las fotos: hub = 0 y las puntuaciones son 1, 0, 0, 0, 0.
        // Media 0,2, desviación 0,4: z(1) = 2,0 (dentro) y z(0) = -0,5 (fuera).
        var engine = new FakeSearchEngine(text => text == "consulta" ? SearchData.Basis(0) : SearchData.Basis(9));
        var options = new ContentSearchOptions { ConceptBank = new[] { "cielo" } };
        var search = new ContentSearch(session, engine.CreateClient(), options);

        var hits = await search.SearchAsync("consulta", TestToken);

        Assert.Equal(new[] { high }, hits.Select(hit => hit.PhotoId).ToArray());
        Assert.Equal(1f, hits[0].Score);
    }

    [Fact]
    public async Task MaxResultsLimitsTheNumberOfHits()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long high = SearchData.AddImage(session, "alta.jpg", SearchData.Correlated(0, 1, 0.9));
        long medium = SearchData.AddImage(session, "media.jpg", SearchData.Correlated(0, 1, 0.7));
        SearchData.AddImage(session, "baja.jpg", SearchData.Correlated(0, 1, 0.5));

        var engine = new FakeSearchEngine(text => text == "consulta" ? SearchData.Basis(0) : SearchData.Basis(9));
        var search = new ContentSearch(session, engine.CreateClient(), new ContentSearchOptions
        {
            ConceptBank = new[] { "cielo" },
            MinZScore = double.NegativeInfinity,
            MaxResults = 2,
        });

        var hits = await search.SearchAsync("consulta", TestToken);

        Assert.Equal(new[] { high, medium }, hits.Select(hit => hit.PhotoId).ToArray());
    }

    // --- Corrección de «hubness»: una foto comodín no puede ganar a la específica ---

    [Fact]
    public async Task HubCorrectionRanksTheSpecificPhotoAboveTheJackOfAllTrades()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);

        // Con el banco [cielo, coche], la foto comodín tiene más coseno crudo con la
        // consulta (0,60 > 0,55), pero también con todos los conceptos, así que su hub
        // (0,565) se come la ventaja y queda por debajo de la específica (0,133 > 0,036).
        var specific = SearchData.Correlated(0, 1, 0.55);
        var jack = new float[SearchData.Dimension];
        jack[0] = 0.6f;
        jack[1] = 0.6f;
        jack[2] = (float)Math.Sqrt(0.28);

        long specificId = SearchData.AddImage(session, "especifica.jpg", specific);
        long jackId = SearchData.AddImage(session, "comodin.jpg", jack);

        var engine = new FakeSearchEngine(text => text switch
        {
            "consulta" => SearchData.Basis(0),
            "cielo" => SearchData.Basis(1),
            "coche" => SearchData.Basis(2),
            _ => SearchData.Basis(9),
        });
        var options = new ContentSearchOptions
        {
            ConceptBank = new[] { "cielo", "coche" },
            MinZScore = double.NegativeInfinity,
        };
        var search = new ContentSearch(session, engine.CreateClient(), options);

        var hits = await search.SearchAsync("consulta", TestToken);

        // El código antiguo (coseno crudo) habría puesto primero al comodín.
        Assert.True(TensorPrimitives.Dot(jack, SearchData.Basis(0)) >
            TensorPrimitives.Dot(specific, SearchData.Basis(0)));
        Assert.Equal(new[] { specificId, jackId }, hits.Select(hit => hit.PhotoId).ToArray());
    }

    [Fact]
    public async Task ZeroStandardDeviationReturnsAllRowsWithoutCutting()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long one = SearchData.AddImage(session, "una.jpg", SearchData.Basis(0));
        long two = SearchData.AddImage(session, "dos.jpg", SearchData.Basis(0));
        long three = SearchData.AddImage(session, "tres.jpg", SearchData.Basis(0));

        // Todas las fotos tienen la misma puntuación corregida: desviación cero.
        var engine = new FakeSearchEngine(text => text == "consulta" ? SearchData.Basis(0) : SearchData.Basis(9));
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { ConceptBank = new[] { "cielo" } });

        var hits = await search.SearchAsync("consulta", TestToken);

        Assert.Equal(new[] { one, two, three }.OrderBy(id => id),
            hits.Select(hit => hit.PhotoId).OrderBy(id => id));
    }

    [Fact]
    public async Task ConceptBankIsVectorizedOnlyOnceAcrossSearches()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "una.jpg", SearchData.Basis(0));
        SearchData.AddImage(session, "dos.jpg", SearchData.Basis(1));

        var engine = new FakeSearchEngine(text => text switch
        {
            "uno" => SearchData.Basis(0),
            "dos" => SearchData.Basis(1),
            _ => SearchData.Basis(9),
        });
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { MinZScore = double.NegativeInfinity });

        int bankSize = new ContentSearchOptions().ConceptBank.Count;
        Assert.Equal(52, bankSize);

        await search.SearchAsync("uno", TestToken);
        await search.SearchAsync("dos", TestToken);

        // 52 conceptos una sola vez + una consulta distinta por búsqueda.
        Assert.Equal(bankSize + 2, engine.TextCalls);
    }

    [Fact]
    public void ConceptBankHasTheFiftyTwoDocumentedWords()
    {
        string[] expected =
        {
            "persona", "gente", "interior", "exterior", "objeto", "comida", "animal", "coche",
            "edificio", "calle", "texto", "documento", "pantalla", "paisaje", "cielo", "agua",
            "árbol", "planta", "mueble", "cama", "ropa", "cara", "mano", "niño", "bebé",
            "noche", "día", "ciudad", "campo", "casa", "habitación", "cocina", "baño", "libro",
            "papel", "foto", "dibujo", "arte", "luz", "sombra", "color", "blanco", "negro",
            "suelo", "pared", "ventana", "puerta", "mesa", "silla", "juguete", "tienda", "cartel",
        };

        Assert.Equal(expected, new ContentSearchOptions().ConceptBank);
    }

    // --- Criterio 4: SimilarToPhotoAsync excluye la propia foto ---

    [Fact]
    public async Task SimilarToPhotoExcludesItself()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long playa1 = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        long playa2 = SearchData.AddImage(session, "playa_2.jpg", SearchData.Correlated(0, 1, 0.95));
        SearchData.AddImage(session, "coche_1.jpg", SearchData.Basis(1));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        var hits = await search.SimilarToPhotoAsync(playa1, TestToken);

        Assert.Equal(new[] { playa2 }, hits.Select(hit => hit.PhotoId).ToArray());
        Assert.Equal(0, engine.TextCalls);
    }

    // --- Criterio 5: tras Invalidate y un vector nuevo, aparece en resultados ---

    [Fact]
    public async Task NewVectorAppearsAfterInvalidate()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        float[] playa = SearchData.Basis(0);
        SearchData.AddImage(session, "playa_1.jpg", playa);
        SearchData.AddImage(session, "playa_2.jpg", SearchData.Correlated(0, 1, 0.95));

        var engine = new FakeSearchEngine(_ => playa);
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Equal(2, (await search.SearchAsync("playa", TestToken)).Count);

        SearchData.AddImage(session, "playa_3.jpg", SearchData.Correlated(0, 1, 0.97));
        Assert.Equal(2, (await search.SearchAsync("playa", TestToken)).Count);

        search.Invalidate();
        Assert.Equal(3, (await search.SearchAsync("playa", TestToken)).Count);
    }

    // --- Sin modelo o sin fotos indexadas, y fotos ausentes ---

    [Fact]
    public async Task WithoutImageTextModelReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        var engine = new FakeSearchEngine(_ => SearchData.Basis(0)) { ImageTextModelId = null };
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Empty(await search.SearchAsync("playa", TestToken));
        Assert.Equal(0, await search.IndexedCountAsync(TestToken));
        Assert.Equal(0, engine.TextCalls);
    }

    [Fact]
    public async Task WithoutIndexedPhotosReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Empty(await search.SearchAsync("playa", TestToken));
        Assert.Equal(0, engine.TextCalls);
    }

    [Fact]
    public async Task MissingPhotosAreExcluded()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long photo = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        session.Db.Catalog.SetMissing(photo, true);

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Empty(await search.SearchAsync("playa", TestToken));
        Assert.Equal(0, await search.IndexedCountAsync(TestToken));
    }

    [Fact]
    public async Task IndexedCountCountsOnlyPresentPhotosWithVector()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        SearchData.AddImage(session, "playa_2.jpg", SearchData.Correlated(0, 1, 0.95));
        long missing = SearchData.AddImage(session, "coche_1.jpg", SearchData.Basis(1));
        session.Db.Catalog.SetMissing(missing, true);

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Equal(2, await search.IndexedCountAsync(TestToken));
    }

    // --- Errores y caché de vectores de texto ---

    [Fact]
    public async Task EngineUnavailableExceptionPropagates()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        var engine = new FakeSearchEngine(_ => SearchData.Basis(0)) { AlwaysUnavailable = true };
        var search = new ContentSearch(session, engine.CreateClient());

        await Assert.ThrowsAsync<EngineUnavailableException>(() => search.SearchAsync("playa", TestToken));
    }

    [Fact]
    public async Task RepeatedQueriesUseTheCachedTextVector()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { ConceptBank = new[] { "concepto" } });

        await search.SearchAsync("playa", TestToken);
        Assert.Equal(2, engine.TextCalls); // concepto + consulta
        await search.SearchAsync("playa", TestToken);

        Assert.Equal(2, engine.TextCalls);
    }

    // --- Correcciones del revisor ---

    [Fact]
    public async Task VectorsOfAnotherModelAreIgnored()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long indexed = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        long other = SearchData.AddPhoto(session, "playa_otra.jpg");
        session.Vectors.PutImageVector(other, "otro-modelo", SearchData.Basis(0));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Equal(new[] { indexed },
            (await search.SearchAsync("playa", TestToken)).Select(hit => hit.PhotoId).ToArray());
        Assert.Equal(1, await search.IndexedCountAsync(TestToken));
    }

    [Fact]
    public async Task SimilarToUnknownPhotoReturnsEmpty()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        Assert.Empty(await search.SimilarToPhotoAsync(9999, TestToken));
    }

    [Fact]
    public async Task SimilarToPhotoAppliesTheRelativeCutoff()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long target = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        long near = SearchData.AddImage(session, "playa_2.jpg", SearchData.Correlated(0, 1, 0.95));
        long close = SearchData.AddImage(session, "playa_3.jpg", SearchData.Correlated(0, 1, 0.9));
        SearchData.AddImage(session, "coche_1.jpg", SearchData.Correlated(0, 1, 0.7));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        var hits = await search.SimilarToPhotoAsync(target, TestToken);

        // 0,85 × 0,95 = 0,8075: se queda 0,9 y se cae 0,7.
        Assert.Equal(new[] { near, close }, hits.Select(hit => hit.PhotoId).ToArray());
    }

    [Fact]
    public async Task SimilarToPhotoWithoutPositiveScoresKeepsThem()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        long target = SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));
        SearchData.AddImage(session, "otra_1.jpg", SearchData.Correlated(0, 1, -1));
        SearchData.AddImage(session, "otra_2.jpg", SearchData.Correlated(0, 1, -1));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        var hits = await search.SimilarToPhotoAsync(target, TestToken);

        Assert.Equal(2, hits.Count);
    }

    [Fact]
    public async Task TextVectorWithDifferentDimensionThrows()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));

        var engine = new FakeSearchEngine(_ => new float[8]);
        var search = new ContentSearch(session, engine.CreateClient());

        await Assert.ThrowsAsync<InvalidOperationException>(() => search.SearchAsync("playa", TestToken));
    }

    [Fact]
    public async Task ImageVectorsWithDifferentDimensionsThrow()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "uno.jpg", SearchData.Basis(0));
        SearchData.AddImage(session, "dos.jpg", new float[8]);

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient());

        await Assert.ThrowsAsync<InvalidOperationException>(() => search.IndexedCountAsync(TestToken));
    }

    [Fact]
    public async Task InvalidateClearsTheTextCache()
    {
        using var tmp = new TempDir();
        using var session = CollectionSession.Open(tmp.Root);
        SearchData.AddImage(session, "playa_1.jpg", SearchData.Basis(0));

        var engine = new FakeSearchEngine(_ => SearchData.Basis(0));
        var search = new ContentSearch(session, engine.CreateClient(),
            new ContentSearchOptions { ConceptBank = new[] { "concepto" } });

        await search.SearchAsync("playa", TestToken);
        Assert.Equal(2, engine.TextCalls); // concepto + consulta

        search.Invalidate();
        await search.SearchAsync("playa", TestToken);

        Assert.Equal(4, engine.TextCalls);
    }
}
