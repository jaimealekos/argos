using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml;
using Argos.Core.Collections;
using Argos.Core.Model;
using Argos.Core.Storage;

namespace Argos.Core.Export;

/// <summary>
/// Escribe el XMP estándar de Argos (estrellas, escoger, color, personas y regiones MWG)
/// con el árbol espejo `_argos\xmp\<rel_path>.xmp`, legible por digiKam y Lightroom.
/// </summary>
public sealed class XmpWriter
{
    private const string XmpNs = "http://ns.adobe.com/xap/1.0/";
    private const string DcNs = "http://purl.org/dc/elements/1.1/";
    private const string ExifNs = "http://ns.adobe.com/exif/1.0/";
    private const string DigiKamNs = "http://www.digikam.org/ns/1.0/";
    private const string MwgRsNs = "http://www.metadataworkinggroup.com/schemas/regions/";
    private const string StAreaNs = "http://ns.adobe.com/xmp/sType/Area#";
    private const string StDimNs = "http://ns.adobe.com/xap/1.0/sType/Dimensions#";
    private const string RdfNs = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
    private const string XNs = "adobe:ns:meta/";

    private const string PacketId = "W5M0MpCehiHzreSzNTczkc9d";
    private const string PacketBegin = "\uFEFF";

    private readonly CollectionSession _session;

    /// <summary>Crea el escritor sobre una colección abierta.</summary>
    public XmpWriter(CollectionSession session) =>
        _session = session ?? throw new ArgumentNullException(nameof(session));

    /// <summary>XML XMP completo de una foto, listo para guardar como sidecar.</summary>
    public string BuildXmp(long photoId)
    {
        Photo photo = _session.Db.Catalog.GetPhoto(photoId)
            ?? throw new InvalidOperationException($"No existe la foto {photoId}.");

        var regions = ReadConfirmedRegions(photo);
        var tags = new List<string>();
        foreach ((string name, _) in regions)
        {
            string tag = "Personas/" + name;
            if (!tags.Contains(tag))
                tags.Add(tag);
        }
        tags.Sort(StringComparer.OrdinalIgnoreCase);

        var builder = new StringBuilder(1024);
        var settings = new XmlWriterSettings
        {
            Indent = true,
            OmitXmlDeclaration = true,
            Encoding = ExportSupport.Utf8NoBom,
            NewLineHandling = NewLineHandling.None,
        };

        using (XmlWriter writer = XmlWriter.Create(builder, settings))
        {
            writer.WriteProcessingInstruction("xpacket",
                string.Format(CultureInfo.InvariantCulture, "begin=\"{0}\" id=\"{1}\"", PacketBegin, PacketId));

            writer.WriteStartElement("x", "xmpmeta", XNs);
            writer.WriteStartElement("rdf", "RDF", RdfNs);
            writer.WriteStartElement("rdf", "Description", RdfNs);
            writer.WriteAttributeString("rdf", "about", RdfNs, string.Empty);

            writer.WriteAttributeString("xmlns", "xmp", null, XmpNs);
            writer.WriteAttributeString("xmlns", "dc", null, DcNs);
            writer.WriteAttributeString("xmlns", "exif", null, ExifNs);
            writer.WriteAttributeString("xmlns", "digiKam", null, DigiKamNs);
            writer.WriteAttributeString("xmlns", "mwg-rs", null, MwgRsNs);
            writer.WriteAttributeString("xmlns", "stArea", null, StAreaNs);
            writer.WriteAttributeString("xmlns", "stDim", null, StDimNs);

            WriteScalars(writer, photo);
            WriteTags(writer, "dc", "subject", tags);
            WriteTags(writer, "digiKam", "TagsList", tags);
            WriteDescription(writer, photo.Note);
            (int width, int height) = ExportSupport.RotateDimensions(photo.Width, photo.Height, photo.UserRotation);
            WriteRegions(writer, width, height, regions);

            writer.WriteEndElement();
            writer.WriteEndElement();
            writer.WriteEndElement();

            writer.WriteProcessingInstruction("xpacket", "end=\"w\"");
        }

        return builder.ToString();
    }

    /// <summary>
    /// Escribe un XMP por foto en `_argos\xmp`; con <paramref name="photoIds"/> nulo, todas.
    /// </summary>
    public async Task<ExportResult> WriteMirrorAsync(IReadOnlyList<long>? photoIds, IProgress<ExportProgress>? p,
        CancellationToken ct)
    {
        if (_session.ReadOnly)
            throw new ReadOnlyCatalogException(_session.ReadOnlyReason ?? "la colección se abrió en solo lectura");

        Directory.CreateDirectory(_session.XmpDir);

        return await Task.Run(() =>
        {
            var catalog = _session.Db.Catalog;
            var photos = new List<Photo>();
            int failed = 0;
            var errors = new List<string>();

            if (photoIds is null)
            {
                photos.AddRange(catalog.GetPhotos());
            }
            else
            {
                foreach (long id in photoIds)
                {
                    Photo? photo = catalog.GetPhoto(id);
                    if (photo is null)
                    {
                        failed++;
                        errors.Add($"No existe la foto {id}.");
                    }
                    else
                    {
                        photos.Add(photo);
                    }
                }
            }

            int written = 0;
            for (int index = 0; index < photos.Count; index++)
            {
                ExportSupport.ThrowIfCancelled(ct);
                Photo photo = photos[index];
                try
                {
                    string relative = photo.RelPath.Replace('/', Path.DirectorySeparatorChar) + ".xmp";
                    string target = Path.Combine(_session.XmpDir, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.WriteAllText(target, BuildXmp(photo.Id), ExportSupport.Utf8NoBom);
                    written++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed++;
                    errors.Add($"{photo.FileName}: {ex.Message}");
                }

                ExportSupport.Report(p, index + 1, photos.Count, photo.FileName);
            }

            return new ExportResult(written, failed, errors, _session.XmpDir);
        }, ct);
    }

    private void WriteScalars(XmlWriter writer, Photo photo)
    {
        writer.WriteAttributeString("xmp", "Rating", XmpNs,
            Math.Clamp(photo.Rating, 0, 5).ToString(CultureInfo.InvariantCulture));

        if (photo.Color != ColorLabel.None)
            writer.WriteAttributeString("xmp", "Label", XmpNs, photo.Color.ToString());

        writer.WriteAttributeString("digiKam", "ColorLabel", DigiKamNs,
            ((int)photo.Color).ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("digiKam", "PickLabel", DigiKamNs,
            ((int)photo.Pick).ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(photo.Taken))
            writer.WriteAttributeString("exif", "DateTimeOriginal", ExifNs, photo.Taken);
    }

    private static void WriteTags(XmlWriter writer, string prefix, string name, IReadOnlyList<string> tags)
    {
        if (tags.Count == 0)
            return;

        writer.WriteStartElement(prefix, name, prefix == "dc" ? DcNs : DigiKamNs);
        writer.WriteStartElement("rdf", "Bag", RdfNs);
        foreach (string tag in tags)
            writer.WriteElementString("rdf", "li", RdfNs, tag);
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteDescription(XmlWriter writer, string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
            return;

        writer.WriteStartElement("dc", "description", DcNs);
        writer.WriteStartElement("rdf", "Alt", RdfNs);
        writer.WriteStartElement("rdf", "li", RdfNs);
        writer.WriteAttributeString("xml", "lang", null, "x-default");
        writer.WriteString(note);
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
    }

    private static void WriteRegions(XmlWriter writer, int width, int height, IReadOnlyList<(string Name, NormRect Rect)> regions)
    {
        if (regions.Count == 0)
            return;

        writer.WriteStartElement("mwg-rs", "Regions", MwgRsNs);
        writer.WriteAttributeString("rdf", "parseType", RdfNs, "Resource");

        writer.WriteStartElement("mwg-rs", "AppliedToDimensions", MwgRsNs);
        writer.WriteAttributeString("stDim", "w", StDimNs, width.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("stDim", "h", StDimNs, height.ToString(CultureInfo.InvariantCulture));
        writer.WriteAttributeString("stDim", "unit", StDimNs, "pixel");
        writer.WriteEndElement();

        writer.WriteStartElement("mwg-rs", "RegionList", MwgRsNs);
        writer.WriteStartElement("rdf", "Bag", RdfNs);
        foreach ((string name, NormRect rect) in regions)
        {
            double centerX = rect.X + rect.W / 2;
            double centerY = rect.Y + rect.H / 2;

            writer.WriteStartElement("rdf", "li", RdfNs);
            writer.WriteAttributeString("rdf", "parseType", RdfNs, "Resource");
            writer.WriteElementString("mwg-rs", "Name", MwgRsNs, name);
            writer.WriteElementString("mwg-rs", "Type", MwgRsNs, "Face");

            writer.WriteStartElement("mwg-rs", "Area", MwgRsNs);
            writer.WriteAttributeString("stArea", "x", StAreaNs, Number(centerX));
            writer.WriteAttributeString("stArea", "y", StAreaNs, Number(centerY));
            writer.WriteAttributeString("stArea", "w", StAreaNs, Number(rect.W));
            writer.WriteAttributeString("stArea", "h", StAreaNs, Number(rect.H));
            writer.WriteAttributeString("stArea", "unit", StAreaNs, "normalized");
            writer.WriteEndElement();

            writer.WriteEndElement();
        }
        writer.WriteEndElement();
        writer.WriteEndElement();

        writer.WriteEndElement();
    }

    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private List<(string Name, NormRect Rect)> ReadConfirmedRegions(Photo photo)
    {
        var regions = new List<(string, NormRect)>();
        foreach ((string name, NormRect rect) in ExportSupport.ConfirmedPeople(_session, photo.Id))
            regions.Add((name, ExportSupport.RotateRect(rect, photo.UserRotation)));
        return regions;
    }
}
