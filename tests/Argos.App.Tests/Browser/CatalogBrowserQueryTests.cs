using Argos.App.Tests.Base;
using Argos.Core.Model;
using Argos.Core.Queries;
using Argos.Core.Storage;
using Xunit;

namespace Argos.App.Tests.Browser;

/// <summary>Lecturas por lotes que usa la rejilla: contador, resúmenes y fotos por identificador.</summary>
public class CatalogBrowserQueryTests
{
    [Fact]
    public async Task GetPhotoSummaries_ReturnsRatingFacesAndAudioInOneBatch()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);

        Catalog catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos();
        long first = photos[0].Id;
        long second = photos[1].Id;

        catalog.SetRating(new[] { first }, 4);
        catalog.SetColor(new[] { first }, ColorLabel.Red);
        catalog.SetPick(new[] { second }, Pick.Accepted);
        catalog.SetPhotoNote(first, "una nota");
        catalog.AddRecording(second, "voz.wav", 1200);
        catalog.InsertFace(new NewFace(first, new NormRect(0.1, 0.1, 0.2, 0.2), null, FaceState.Unconfirmed, FaceSource.Detector, null));
        catalog.InsertFace(new NewFace(first, new NormRect(0.4, 0.4, 0.2, 0.2), null, FaceState.Confirmed, FaceSource.Manual, null));

        IReadOnlyDictionary<long, PhotoSummary> summaries = catalog.GetPhotoSummaries(new[] { first, second });

        PhotoSummary summary = summaries[first];
        Assert.Equal(4, summary.Rating);
        Assert.Equal(ColorLabel.Red, summary.Color);
        Assert.True(summary.HasNote);
        Assert.False(summary.HasAudio);
        Assert.Equal(2, summary.FaceCount);
        Assert.True(summary.HasUnnamedFaces);

        PhotoSummary other = summaries[second];
        Assert.Equal(Pick.Accepted, other.Pick);
        Assert.True(other.HasAudio);
        Assert.Equal(1, other.AudioCount);
        Assert.False(other.HasNote);         // una grabación ya no cuenta como nota de texto (tarea 123)
        Assert.Equal(0, other.FaceCount);
        services.CloseCollection();
    }

    [Fact]
    public async Task FiltersForTextNoteAndAudio_AreSeparateAndCombinable()
    {
        using var tmp = new TempCollection();
        tmp.WriteJpeg("A/1.jpg");
        tmp.WriteJpeg("A/2.jpg");
        tmp.WriteJpeg("A/3.jpg");
        var services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;
        var photos = catalog.GetPhotos().OrderBy(photo => photo.FileName).ToArray();
        catalog.SetPhotoNote(photos[0].Id, "una nota");
        catalog.AddRecording(photos[1].Id, "voz.wav", 1200);
        var query = new PhotoQuery(services.Session.Db);

        Assert.Equal(new[] { photos[0].Id }, query.Run(new PhotoFilter { HasNote = true }, PhotoSort.FolderThenName));
        Assert.Equal(new[] { photos[1].Id }, query.Run(new PhotoFilter { HasAudio = true }, PhotoSort.FolderThenName));
        Assert.Empty(query.Run(new PhotoFilter { HasNote = true, HasAudio = true }, PhotoSort.FolderThenName));
        services.CloseCollection();
    }

    [Fact]
    public async Task CountPhotosAndGetPhotosByIds_ReturnAllPhotos()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);
        Catalog catalog = services.Session!.Db.Catalog;

        Assert.Equal(7, catalog.CountPhotos());

        long[] ids = catalog.GetPhotos().Take(3).Select(photo => photo.Id).ToArray();
        IReadOnlyDictionary<long, Photo> byId = catalog.GetPhotosByIds(ids);

        Assert.Equal(3, byId.Count);
        Assert.All(ids, id => Assert.True(byId.ContainsKey(id)));
        services.CloseCollection();
    }

    [Fact]
    public async Task RunRefs_ReturnsIdsAndFileNamesInNaturalOrder()
    {
        using var tmp = new TempCollection();
        BrowserTestSupport.WriteStandardCollection(tmp);
        var services = await BrowserTestSupport.OpenAsync(tmp);

        var query = new PhotoQuery(services.Session!.Db);
        IReadOnlyList<PhotoRef> refs = query.RunRefs(
            new PhotoFilter { FolderRelPath = "1989.08.11 Playa", IncludeSubfolders = true },
            PhotoSort.FolderThenName);

        Assert.Equal(new[] { "foto-1.jpg", "foto-2.jpg", "foto-10.jpg" },
            refs.Select(reference => reference.FileName).ToArray());
        services.CloseCollection();
    }
}
