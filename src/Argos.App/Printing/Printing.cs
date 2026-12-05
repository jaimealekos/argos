using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Xps;
using System.Xml;
using Argos.Core.Printing;

namespace Argos.App.Printing;

/// <summary>Una cola de impresión tal como la nombra el spooler.</summary>
public sealed record PrinterInfo(string Name, bool IsDefault);

/// <summary>
/// Una opción de una característica del esquema de impresión: la clave que el controlador espera
/// y el nombre que quiere mostrar, que rara vez coinciden.
/// </summary>
public sealed record PrintOption(string Key, string Display, double WidthMm = 0, double HeightMm = 0)
{
    /// <summary>Proporción entre el lado mayor y el menor; 0 si no hay dimensiones.</summary>
    public double Aspect => WidthMm > 0 && HeightMm > 0 ? Math.Max(WidthMm, HeightMm) / Math.Min(WidthMm, HeightMm) : 0;

    /// <summary>Etiqueta de la lista: centímetros primero y el nombre del controlador después.</summary>
    public string Label => WidthMm > 0 && HeightMm > 0
        ? $"{Cm(WidthMm)} × {Cm(HeightMm)} cm   ·   {Display}"
        : Display;

    private static string Cm(double mm)
        => (mm / 10.0).ToString("0.#", CultureInfo.InvariantCulture);

    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>Lo que una cola puede hacer, leído de sus propias PrintCapabilities.</summary>
public sealed class PrinterCaps
{
    /// <summary>Nombre completo de la cola.</summary>
    public required string Queue { get; init; }

    /// <summary>Tamaños de papel.</summary>
    public PrintOption[] MediaSizes { get; init; } = [];

    /// <summary>Tipos de papel.</summary>
    public PrintOption[] MediaTypes { get; init; } = [];

    /// <summary>Niveles de calidad.</summary>
    public PrintOption[] Qualities { get; init; } = [];

    /// <summary>Bandejas de entrada.</summary>
    public PrintOption[] InputBins { get; init; } = [];

    /// <summary>Admite impresión sin márgenes.</summary>
    public bool Borderless { get; init; }

    /// <summary>Máximo de copias por trabajo.</summary>
    public int MaxCopies { get; init; } = 1;

    /// <summary>Perfiles ICC que parecen de esta impresora, mejor candidato primero.</summary>
    public string[] Profiles { get; init; } = [];
}

/// <summary>Todo lo que decide la pantalla de impresión, en el vocabulario del controlador.</summary>
public sealed record PrintJob(string Queue, string? MediaSize, string? MediaType, string? Quality,
                              string? InputBin, bool Borderless, bool Landscape, int Copies,
                              string? ProfilePath);

/// <summary>Resultado de enviar un papel a la impresora.</summary>
public sealed record PrintSendResult(bool Ok, string Message);

/// <summary>
/// La ruta de impresión: System.Printing y ReachFramework, sin PresentationFramework. Todo se
/// escribe sobre el XML del ticket porque las propiedades tipadas solo conocen las claves
/// estándar y los controladores reales usan su propio espacio de nombres.
/// </summary>
public static class Printing
{
    private const string Psf = "http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework";
    private const double CmToDiu = 96.0 / 2.54;

    /// <summary>Colas locales y conectadas, la predeterminada primero.</summary>
    public static PrinterInfo[] Queues()
    {
        try
        {
            string? preferred = null;
            try
            {
                using PrintQueue? defaultQueue = LocalPrintServer.GetDefaultPrintQueue();
                preferred = defaultQueue?.FullName;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Sin cola predeterminada se sigue con la lista.
            }

            using var server = new LocalPrintServer();
            var list = new List<PrinterInfo>();
            foreach (PrintQueue queue in server.GetPrintQueues(
                         [EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]))
            {
                using (queue)
                {
                    list.Add(new PrinterInfo(queue.FullName,
                        string.Equals(queue.FullName, preferred, StringComparison.OrdinalIgnoreCase)));
                }
            }

            return [.. list.OrderByDescending(p => p.IsDefault)
                           .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo enumerar las impresoras: {ex.Message}");
            return [];
        }
    }

    /// <summary>Pregunta a la cola qué puede hacer. Null si no se puede leer.</summary>
    public static PrinterCaps? Read(string queue)
    {
        try
        {
            using var server = new LocalPrintServer();
            using PrintQueue printQueue = server.GetPrintQueue(queue);

            XmlDocument caps = CapsXml(printQueue);
            XmlNamespaceManager ns = Ns(caps);

            int copies = 1;
            try
            {
                copies = printQueue.GetPrintCapabilities().MaxCopyCount ?? 1;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Sin máximo declarado se ofrece una copia.
            }

            return new PrinterCaps
            {
                Queue = printQueue.FullName,
                MediaSizes = Options(caps, ns, "psk:PageMediaSize"),
                MediaTypes = Options(caps, ns, "psk:PageMediaType"),
                Qualities = Options(caps, ns, "psk:PageOutputQuality"),
                InputBins = Options(caps, ns, "psk:PageInputBin"),
                Borderless = Options(caps, ns, "psk:PageBorderless").Any(o => o.Key == "psk:Borderless"),
                MaxCopies = Math.Max(1, copies),
                Profiles = ProfilesFor(printQueue),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo leer las capacidades de '{queue}': {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Busca una opción por nombre visible, clave exacta, clave sin prefijo y, por último,
    /// subcadena. El orden importa: un papel «Premium» es subcadena de «Ultra Premium».
    /// </summary>
    public static PrintOption? Pick(PrintOption[] options, params string[] names)
    {
        foreach (string name in names)
        {
            PrintOption? hit =
                options.FirstOrDefault(o => o.Display.Equals(name, StringComparison.CurrentCultureIgnoreCase))
                ?? options.FirstOrDefault(o => o.Key.Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault(o => Tail(o.Key).Equals(name, StringComparison.OrdinalIgnoreCase))
                ?? options.FirstOrDefault(o => o.Display.Contains(name, StringComparison.CurrentCultureIgnoreCase));
            if (hit is not null)
                return hit;
        }

        return null;
    }

    /// <summary>El papel cuya forma se acerca más a la hoja elegida.</summary>
    public static PrintOption? BestMedia(PrinterCaps caps, PrintSize sheet)
    {
        double want = Math.Max(sheet.WidthCm, sheet.HeightCm) / Math.Min(sheet.WidthCm, sheet.HeightCm);
        PrintOption? best = null;
        double bestError = double.MaxValue;

        foreach (PrintOption media in caps.MediaSizes)
        {
            if (media.Aspect <= 0)
                continue;

            double area = media.WidthMm * media.HeightMm / 100.0;
            double sheetArea = sheet.WidthCm * sheet.HeightCm;
            double error = Math.Abs(media.Aspect - want) / want + 0.35 * Math.Abs(Math.Log(area / sheetArea));
            if (error < bestError)
            {
                bestError = error;
                best = media;
            }
        }

        return best;
    }

    /// <summary>Envía el papel a la impresora. Un error se cuenta, no se propaga.</summary>
    public static PrintSendResult Send(PreparedPrint sheet, PrintJob job)
    {
        try
        {
            using var server = new LocalPrintServer();
            using PrintQueue queue = server.GetPrintQueue(job.Queue);

            PrintTicket ticket = BuildTicket(queue, job, out string note);
            PrintCapabilities caps = queue.GetPrintCapabilities(ticket);

            BitmapSource ink = ToPrinterSpace(sheet.Sheet, job.ProfilePath);
            DrawingVisual page = Compose(ink, sheet.Size, caps, job.Borderless);

            XpsDocumentWriter writer = PrintQueue.CreateXpsDocumentWriter(queue);
            writer.Write(page, ticket);

            string copies = job.Copies == 1 ? "" : $" ×{job.Copies}";
            return new PrintSendResult(true,
                $"Enviado a {queue.FullName}: {sheet.Size.Name}{copies}{note}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo imprimir: {ex.Message}");
            return new PrintSendResult(false,
                $"No se pudo imprimir: {ex.Message}. Comprueba que la impresora está encendida y disponible.");
        }
    }

    /// <summary>
    /// Hace todo lo de <see cref="Send"/> salvo gastar papel: el ticket validado, la conversión de
    /// color y dónde cae la hoja en la página. Comprobable sin una impresora real.
    /// </summary>
    public static string DryRun(PreparedPrint sheet, PrintJob job)
    {
        try
        {
            using var server = new LocalPrintServer();
            using PrintQueue queue = server.GetPrintQueue(job.Queue);

            PrintTicket ticket = BuildTicket(queue, job, out string note);
            PrintCapabilities caps = queue.GetPrintCapabilities(ticket);

            var final = new XmlDocument();
            using (Stream stream = ticket.GetXmlStream()) final.Load(stream);
            XmlNamespaceManager ns = Ns(final);

            var builder = new System.Text.StringBuilder();
            builder.AppendLine($"cola\t{queue.FullName}");
            foreach (string feature in new[]
                     {
                         "psk:PageMediaSize", "psk:PageMediaType", "psk:PageOutputQuality",
                         "psk:PageInputBin", "psk:PageBorderless", "psk:PageOrientation",
                         "psk:PageColorManagement", "psk:PageOutputColor",
                     })
            {
                builder.AppendLine($"{Tail(feature)}\t{Chosen(final, ns, feature) ?? "(sin fijar)"}");
            }

            builder.AppendLine($"copias\t{ticket.CopyCount}");

            if (job.ProfilePath is not null)
            {
                try
                {
                    BitmapSource ink = ToPrinterSpace(sheet.Sheet, job.ProfilePath);
                    builder.AppendLine($"color\tconvertido a {Path.GetFileName(job.ProfilePath)}\t" +
                                       $"{ink.PixelWidth}x{ink.PixelHeight} {ink.Format}");
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    builder.AppendLine($"color\tFALLO DE CONVERSIÓN: {ex.Message}");
                }
            }

            PageImageableArea? area = caps.PageImageableArea;
            double ox = area?.OriginWidth ?? 0, oy = area?.OriginHeight ?? 0;
            double aw = area?.ExtentWidth ?? 0, ah = area?.ExtentHeight ?? 0;
            double iw = sheet.Size.WidthCm * CmToDiu, ih = sheet.Size.HeightCm * CmToDiu;
            if (aw <= 0 || ah <= 0)
            {
                aw = iw;
                ah = ih;
            }

            double scale = job.Borderless ? Math.Max(aw / iw, ah / ih) : Math.Min(aw / iw, ah / ih);
            builder.AppendLine($"área\torigen {ox:0.#},{oy:0.#}\t{aw:0.#} x {ah:0.#} DIU\t" +
                               $"{aw / 96 * 2.54:0.00} x {ah / 96 * 2.54:0.00} cm");
            builder.AppendLine($"hoja\t{iw:0.#} x {ih:0.#} DIU\t{sheet.Size.Name}");
            builder.AppendLine($"escala\t×{scale:0.0000}\t{iw * scale / 96 * 2.54:0.00} x {ih * scale / 96 * 2.54:0.00} cm en papel");
            builder.AppendLine($"recorte\t{Math.Max(0, iw * scale - aw) / 96 * 25.4:0.00} x " +
                               $"{Math.Max(0, ih * scale - ah) / 96 * 25.4:0.00} mm en los bordes");
            if (note.Length > 0)
                builder.AppendLine($"aviso\t{note.Trim()}");
            return builder.ToString();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return $"La prueba en seco de «{job.Queue}» falló: {ex.Message}. " +
                   $"Comprueba que la impresora existe y está encendida.{Environment.NewLine}";
        }
    }

    internal static PrintTicket BuildTicket(PrintQueue queue, PrintJob job, out string note)
    {
        XmlDocument caps = CapsXml(queue);
        XmlNamespaceManager capsNs = Ns(caps);

        var document = new XmlDocument();
        using (Stream stream = queue.DefaultPrintTicket.GetXmlStream()) document.Load(stream);
        XmlNamespaceManager ticketNs = Ns(document);

        (string Feature, string? Want)[] asked =
        [
            ("psk:PageMediaSize", job.MediaSize),
            ("psk:PageMediaType", job.MediaType),
            ("psk:PageOutputQuality", job.Quality),
            ("psk:PageInputBin", job.InputBin),
            ("psk:PageBorderless", job.Borderless ? "psk:Borderless" : "psk:None"),
            ("psk:PageOrientation", job.Landscape ? "psk:Landscape" : "psk:Portrait"),
            ("psk:PageColorManagement", job.ProfilePath is null ? "psk:Driver" : "psk:None"),
        ];
        foreach ((string feature, string? want) in asked)
            Set(document, ticketNs, caps, capsNs, feature, want);

        var streamOut = new MemoryStream();
        document.Save(streamOut);
        streamOut.Position = 0;
        var ticket = new PrintTicket(streamOut) { CopyCount = Math.Max(1, job.Copies) };

        ValidationResult validation = queue.MergeAndValidatePrintTicket(queue.DefaultPrintTicket, ticket);
        PrintTicket done = validation.ValidatedPrintTicket;

        var final = new XmlDocument();
        using (Stream stream = done.GetXmlStream()) final.Load(stream);
        XmlNamespaceManager finalNs = Ns(final);

        var lost = new List<string>();
        foreach ((string feature, string? want) in asked)
        {
            if (want is null)
                continue;

            string? got = Chosen(final, finalNs, feature);
            if (got is not null && got != want)
                lost.Add($"{Tail(feature)} → {Tail(got)}");
        }

        note = lost.Count > 0 ? $"  (el controlador impuso {string.Join(", ", lost)})" : "";
        return done;
    }

    private static DrawingVisual Compose(BitmapSource ink, PrintSize size, PrintCapabilities caps, bool borderless)
    {
        PageImageableArea? area = caps.PageImageableArea;
        double ox = area?.OriginWidth ?? 0, oy = area?.OriginHeight ?? 0;
        double aw = area?.ExtentWidth ?? 0, ah = area?.ExtentHeight ?? 0;

        double iw = size.WidthCm * CmToDiu, ih = size.HeightCm * CmToDiu;
        if (aw <= 0 || ah <= 0)
        {
            aw = iw;
            ah = ih;
            ox = oy = 0;
        }

        double scale = borderless ? Math.Max(aw / iw, ah / ih) : Math.Min(aw / iw, ah / ih);
        double w = iw * scale, h = ih * scale;
        var rect = new Rect(ox + (aw - w) / 2, oy + (ah - h) / 2, w, h);

        var page = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(page, BitmapScalingMode.HighQuality);
        using (DrawingContext dc = page.RenderOpen())
        {
            dc.PushClip(new RectangleGeometry(new Rect(ox, oy, aw, ah)));
            dc.DrawImage(ink, rect);
            dc.Pop();
        }

        return page;
    }

    private static BitmapSource ToPrinterSpace(BitmapSource sheet, string? profilePath)
    {
        if (string.IsNullOrEmpty(profilePath) || !File.Exists(profilePath))
            return sheet;

        var destination = new ColorContext(new Uri(profilePath));
        var srgb = new ColorContext(PixelFormats.Bgr24);
        var converted = new ColorConvertedBitmap(sheet, srgb, destination, PixelFormats.Bgr24);
        converted.Freeze();
        return converted;
    }

    private static void Set(XmlDocument ticket, XmlNamespaceManager ticketNs,
                            XmlDocument caps, XmlNamespaceManager capsNs, string feature, string? option)
    {
        if (string.IsNullOrEmpty(option))
            return;
        if (ticket.SelectSingleNode($"/psf:PrintTicket/psf:Feature[@name='{feature}']", ticketNs) is not XmlElement element)
            return;

        foreach (XmlNode old in element.SelectNodes("psf:Option", ticketNs)!)
            element.RemoveChild(old);

        XmlElement created = ticket.CreateElement("psf", "Option", Psf);
        created.SetAttribute("name", option);
        if (caps.SelectSingleNode($"//psf:Feature[@name='{feature}']/psf:Option[@name='{option}']", capsNs) is XmlElement source)
        {
            foreach (XmlNode scored in source.SelectNodes("psf:ScoredProperty", capsNs)!)
                created.AppendChild(ticket.ImportNode(scored, true));
        }

        element.AppendChild(created);
    }

    private static string? Chosen(XmlDocument doc, XmlNamespaceManager ns, string feature)
        => (doc.SelectSingleNode($"/psf:PrintTicket/psf:Feature[@name='{feature}']/psf:Option", ns)
            as XmlElement)?.GetAttribute("name") is { Length: > 0 } value ? value : null;

    private static XmlDocument CapsXml(PrintQueue queue)
    {
        var doc = new XmlDocument();
        using Stream stream = queue.GetPrintCapabilitiesAsXml();
        doc.Load(stream);
        return doc;
    }

    private static XmlNamespaceManager Ns(XmlDocument doc)
    {
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("psf", Psf);
        return ns;
    }

    private static PrintOption[] Options(XmlDocument caps, XmlNamespaceManager ns, string feature)
    {
        var list = new List<PrintOption>();
        if (caps.SelectSingleNode($"//psf:Feature[@name='{feature}']", ns) is not XmlElement element)
            return [];

        foreach (XmlNode node in element.SelectNodes("psf:Option", ns)!)
        {
            if (node is not XmlElement option)
                continue;

            string key = option.GetAttribute("name");
            if (key.Length == 0)
                continue;

            string display = option.SelectSingleNode("psf:Property[@name='psk:DisplayName']/psf:Value", ns)
                                  ?.InnerText is { Length: > 0 } text ? text : Tail(key);

            list.Add(new PrintOption(key, display,
                Micron(option, ns, "psk:MediaSizeWidth"), Micron(option, ns, "psk:MediaSizeHeight")));
        }

        return [.. list];
    }

    private static double Micron(XmlElement option, XmlNamespaceManager ns, string name)
        => option.SelectSingleNode($"psf:ScoredProperty[@name='{name}']/psf:Value", ns)?.InnerText is { } value
           && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double microns)
            ? microns / 1000.0
            : 0;

    private static string Tail(string key)
    {
        int colon = key.IndexOf(':');
        return colon >= 0 && colon + 1 < key.Length ? key[(colon + 1)..] : key;
    }

    private static string[] ProfilesFor(PrintQueue queue)
    {
        try
        {
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "spool", "drivers", "color");
            if (!Directory.Exists(directory))
                return [];

            string[] words = (queue.QueueDriver?.Name ?? queue.FullName)
                .Split([' ', '(', ')', '_', ','], StringSplitOptions.RemoveEmptyEntries)
                .Where(word => word.Length >= 3 && !word.Equals("Series", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (words.Length == 0)
                return [];

            var scored = new List<(string Path, int Score)>();
            foreach (string file in Directory.EnumerateFiles(directory))
            {
                string extension = Path.GetExtension(file);
                if (!extension.Equals(".icc", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".icm", StringComparison.OrdinalIgnoreCase))
                    continue;

                string name = Path.GetFileNameWithoutExtension(file);
                int score = words.Count(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
                if (score > 0)
                    scored.Add((file, score));
            }

            if (scored.Count == 0)
                return [];

            int best = scored.Max(item => item.Score);
            return [.. scored.Where(item => item.Score == best).Select(item => item.Path)
                             .OrderBy(path => path, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No puedo buscar perfiles de color: {ex.Message}");
            return [];
        }
    }
}
