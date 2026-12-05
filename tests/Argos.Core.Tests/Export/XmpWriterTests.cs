using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Xml.Linq;
using Argos.Core.Collections;
using Argos.Core.Export;
using Argos.Core.Model;
using Argos.Core.Storage;
using Xunit;

namespace Argos.Core.Tests.Export;

public class XmpWriterTests
{
    [Fact]
    public void BuildXmpContainsRatingPersonAndFaceCenter()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/1.jpg", width: 4000, height: 3000, orientation: 1, taken: "1989-08-11T13:00:00");
        long ana = tmp.Session.Db.Catalog.CreatePerson("Ana");
        tmp.AddConfirmedFace(photoId, ana, new NormRect(0.1, 0.2, 0.2, 0.3));
        tmp.Session.Db.Catalog.SetRating(new long[] { photoId }, 4);
        tmp.Session.Db.Catalog.SetColor(new long[] { photoId }, ColorLabel.Red);
        tmp.Session.Db.Catalog.SetPick(new long[] { photoId }, Pick.Accepted);
        tmp.Session.Db.Catalog.SetPhotoNote(photoId, "Playa de vacaciones");

        string xmp = new XmpWriter(tmp.Session).BuildXmp(photoId);

        XDocument document = XDocument.Parse(xmp);
        Assert.Contains("xmp:Rating=\"4\"", xmp);
        Assert.Contains("xmp:Label=\"Red\"", xmp);
        Assert.Contains("digiKam:ColorLabel=\"1\"", xmp);
        Assert.Contains("digiKam:PickLabel=\"3\"", xmp);
        Assert.Contains("Personas/Ana", xmp);
        Assert.Contains("stArea:x=\"0.2\"", xmp);
        Assert.Contains("stArea:y=\"0.35\"", xmp);
        XNamespace mwg = "http://www.metadataworkinggroup.com/schemas/regions/";
        Assert.Equal("Face", document.Descendants(mwg + "Type").Single().Value);
        Assert.Contains("exif:DateTimeOriginal", xmp);
        Assert.Contains("Playa de vacaciones", xmp);
        XNamespace dimensions = "http://ns.adobe.com/xap/1.0/sType/Dimensions#";
        Assert.Equal("4000", document.Descendants().Attributes(dimensions + "w").Single().Value);
    }

    [Fact]
    public void BuildXmpMarksRejectedPhotosWithPickLabel()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/3.jpg", width: 100, height: 80);
        tmp.Session.Db.Catalog.SetPick(new long[] { photoId }, Pick.Rejected);

        string xmp = new XmpWriter(tmp.Session).BuildXmp(photoId);

        Assert.Contains("digiKam:PickLabel=\"1\"", xmp);
        _ = XDocument.Parse(xmp);
    }

    [Fact]
    public void BuildXmpWithoutColorOmitsLabel()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/2.jpg", width: 100, height: 80);

        string xmp = new XmpWriter(tmp.Session).BuildXmp(photoId);

        Assert.DoesNotContain("xmp:Label", xmp);
        Assert.Contains("xmp:Rating=\"0\"", xmp);
        _ = XDocument.Parse(xmp);
    }

    [Fact]
    public void BuildXmpSkipsUnconfirmedFaces()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/4.jpg", width: 100, height: 80);
        long ana = tmp.Session.Db.Catalog.CreatePerson("Ana");
        tmp.AddFace(photoId, ana, new NormRect(0.1, 0.1, 0.2, 0.2), FaceState.Unconfirmed);

        string xmp = new XmpWriter(tmp.Session).BuildXmp(photoId);

        Assert.DoesNotContain("Personas/Ana", xmp);
        Assert.DoesNotContain("mwg-rs:Regions", xmp);
        _ = XDocument.Parse(xmp);
    }

    [Fact]
    public void BuildXmpAppliesUserRotationToDimensionsAndRegions()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/5.jpg", width: 4000, height: 3000);
        long ana = tmp.Session.Db.Catalog.CreatePerson("Ana");
        tmp.AddConfirmedFace(photoId, ana, new NormRect(0.1, 0.2, 0.2, 0.3));
        tmp.Session.Db.Catalog.SetUserRotation(new long[] { photoId }, 90);

        string xmp = new XmpWriter(tmp.Session).BuildXmp(photoId);

        XDocument document = XDocument.Parse(xmp);
        XNamespace dimensions = "http://ns.adobe.com/xap/1.0/sType/Dimensions#";
        Assert.Equal("3000", document.Descendants().Attributes(dimensions + "w").Single().Value);
        Assert.Equal("4000", document.Descendants().Attributes(dimensions + "h").Single().Value);
        Assert.Contains("stArea:x=\"0.65\"", xmp);
        Assert.Contains("stArea:y=\"0.2\"", xmp);
    }

    [Fact]
    public async Task WriteMirrorCreatesExpectedPath()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/1.jpg", width: 100, height: 80);

        ExportResult result = await new XmpWriter(tmp.Session)
            .WriteMirrorAsync(new long[] { photoId }, null, CancellationToken.None);

        string expected = Path.Combine(tmp.Session.XmpDir, "A", "1.jpg.xmp");
        Assert.True(File.Exists(expected), $"Falta {expected}");
        Assert.Equal(1, result.Written);
        Assert.Equal(0, result.Failed);
        _ = XDocument.Load(expected);
    }

    [Fact]
    public async Task WriteMirrorWithNullWritesAllPhotos()
    {
        using var tmp = ExportTemp.Create();
        tmp.AddPhoto("A/1.jpg", width: 100, height: 80);
        tmp.AddPhoto("A/2.jpg", width: 100, height: 80);

        ExportResult result = await new XmpWriter(tmp.Session)
            .WriteMirrorAsync(null, null, CancellationToken.None);

        Assert.Equal(2, result.Written);
        Assert.True(File.Exists(Path.Combine(tmp.Session.XmpDir, "A", "1.jpg.xmp")));
        Assert.True(File.Exists(Path.Combine(tmp.Session.XmpDir, "A", "2.jpg.xmp")));
    }
    [Fact]
    public async Task WriteMirrorInReadOnlyThrowsAndCreatesNothing()
    {
        using var tmp = ExportTemp.Create();
        long photoId = tmp.AddPhoto("A/1.jpg", width: 100, height: 80);
        string root = tmp.Root;
        tmp.Session.Dispose();

        using var readOnly = CollectionSession.Open(root,
            new CollectionOpenOptions(ForceReadOnly: true, ReadOnlyReason: "prueba"));

        await Assert.ThrowsAsync<ReadOnlyCatalogException>(() => new XmpWriter(readOnly)
            .WriteMirrorAsync(new[] { photoId }, null, CancellationToken.None));
        Assert.False(Directory.Exists(readOnly.XmpDir));
    }

}
