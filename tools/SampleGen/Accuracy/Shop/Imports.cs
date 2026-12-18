using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Imports;

internal sealed record PriceRow(string Sku, decimal Price, int Stock);

internal sealed class CsvImporter
{
    private static readonly CultureInfo English = CultureInfo.InvariantCulture;

    public PriceRow Row(string line)
    {
        var fields = line.Split(';');
        return new(fields[0], decimal.Parse(fields[1], NumberStyles.AllowDecimalPoint, English), int.Parse(fields[2], English));
    }

    public int Column(string header, string name)
    {
        var index = Array.IndexOf(header.Split(';'), name);
        return index >= 0 ? index : throw new InvalidDataException($"Column '{name}' not found. Columns in the file: {header}");
    }

    public DateTime Date(string text) => DateTime.ParseExact(text, "yyyy-MM-dd", English);

    public bool Active(string text) => bool.Parse(text);

    public Dictionary<string, PriceRow> Index(string[] lines) => lines.Select(Row).ToDictionary(r => r.Sku);

    public byte Discount(string text) => byte.Parse(text, English);
}

internal sealed class SupplierFiles
{
    public string Read(string path) => File.ReadAllText(path);

    public int CountEntries(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip));
        return archive.Entries.Count;
    }

    public string Unzip(byte[] gzip)
    {
        using var reader = new StreamReader(new GZipStream(new MemoryStream(gzip), CompressionMode.Decompress));
        return reader.ReadToEnd();
    }

    public string Title(string xml) => XDocument.Parse(xml).Root!.Element("title")!.Value;

    public string Decode(byte[] bytes) => new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);

    public DayOfWeek Day(string text) => Enum.Parse<DayOfWeek>(text);

    public string SafeName(string name) =>
        name.Contains("..", StringComparison.Ordinal) ? throw new UnauthorizedAccessException($"File name '{name}' leaves the upload folder.") : name;

    public string ReadTwice()
    {
        var stream = new MemoryStream("sku;price"u8.ToArray());
        using (var first = new StreamReader(stream))
        {
            first.ReadLine();
        }

        return new StreamReader(stream).ReadToEnd();
    }
}

internal sealed class Feed
{
    public int Quantity(string json) => JsonDocument.Parse(json).RootElement.GetProperty("quantity").GetInt32();
}

internal static class ImportEndpoints
{
    private const string Job = "Shop.Imports.PriceImport";
    private const string Files = "Shop.Imports.SupplierFiles";

    public static IEnumerable<Problem> Map()
    {
        var csv = new CsvImporter();
        var files = new SupplierFiles();
        return
        [
            new("import-decimal-comma", Medium, Crash, true, "The price is written with a decimal comma (12,50), and Row accepts only a decimal point.",
                log => log.Handle(Job, "Import {ImportId}, line {Line} failed: {Text}", () => csv.Row("MUG-1;12,50;4"), 4001, 17, "MUG-1;12,50;4")),
            new("import-missing-field", Medium, Crash, true, "The line has only two fields instead of three, so there is no stock field to read.",
                log => log.Handle(Job, "Import {ImportId}, line {Line} failed: {Text}", () => csv.Row("MUG-1;12.50"), 4002, 18, "MUG-1;12.50")),
            new("import-wrong-separator", Hard, Crash, true, "The file separates its fields with commas, but Row splits at semicolons, so the whole line is one field.",
                log => log.Handle(Job, "Import {ImportId}, line {Line} failed: {Text}", () => csv.Row("MUG-1,12.50,4"), 4003, 1, "MUG-1,12.50,4")),
            new("import-empty-stock", Medium, Crash, true, "The stock field at the end of the line is empty, and int.Parse does not accept an empty text.",
                log => log.Handle(Job, "Import {ImportId}, line {Line} failed: {Text}", () => csv.Row("MUG-1;12.50;"), 4004, 33, "MUG-1;12.50;")),
            new("import-renamed-column", Easy, Crash, true, "The supplier's file calls the column 'unit_price', while the import looks for 'price'.",
                log => log.Handle(Job, "Import {ImportId} failed", () => csv.Column("sku;unit_price;stock", "price"), 4005)),
            new("import-date-format", Medium, Crash, true, "The date is written as 18/12/2026, and Date accepts only the form 2026-12-18.",
                log => log.Handle(Job, "Import {ImportId} failed: valid from {Date}", () => csv.Date("18/12/2026"), 4006, "18/12/2026")),
            new("import-bool-yes", Easy, Crash, true, "The field contains 'yes', and bool.Parse understands only True and False.",
                log => log.Handle(Job, "Import {ImportId}, line {Line} failed", () => csv.Active("yes"), 4007, 5)),
            new("import-duplicate-sku", Medium, Crash, true, "The file lists the SKU MUG-1 twice, and Index builds a dictionary with one entry per SKU.",
                log => log.Handle(Job, "Import {ImportId} failed", () => csv.Index(["MUG-1;12.50;4", "CAP-7;19.00;2", "MUG-1;11.00;9"]), 4008)),
            new("import-discount-range", Medium, Crash, false, "The discount is 300, and Discount parses it into a byte, which holds at most 255.",
                log => log.Handle(Job, "Import {ImportId}, line {Line} failed", () => csv.Discount("300"), 4009, 12)),
            new("file-not-found", Easy, Crash, true, "The supplier's folder or price file is not at the configured path.",
                log => log.Handle(Files, "Reading the price file for import {ImportId} failed", () => files.Read("/var/shop/inbox/acme/prices.csv"), 4010)),
            new("file-not-a-zip", Medium, Crash, true, "The uploaded file is called .zip but is not a zip archive; it starts with 'sku;price', so it is a plain CSV.",
                log =>
                {
                    log.Info(Files, "Upload {UploadId}: {File}, first bytes '{Start}'", 4011, "prices.zip", "sku;price");
                    log.Handle(Files, "Opening upload {UploadId} failed", () => files.CountEntries("sku;price\nMUG-1;12.50"u8.ToArray()), 4011);
                }),
            new("file-not-gzip", Medium, Crash, true, "The download is not gzip data although the code unpacks it as gzip; the server had already sent it uncompressed.",
                log =>
                {
                    log.Info(Files, "Download {DownloadId}: Content-Encoding is {Encoding}", 4012, "identity");
                    log.Handle(Files, "Unpacking download {DownloadId} failed", () => files.Unzip("sku;price\nMUG-1;12.50"u8.ToArray()), 4012);
                }),
            new("file-xml-ampersand", Medium, Crash, true, "The XML contains a bare '&' (in 'Cups & Mugs') that should be written as &amp;.",
                log =>
                {
                    log.Info(Files, "Feed {FeedId} line 1: {Xml}", 4013, "<feed><title>Cups & Mugs</title></feed>");
                    log.Handle(Files, "Reading feed {FeedId} failed", () => files.Title("<feed><title>Cups & Mugs</title></feed>"), 4013);
                }),
            new("file-xml-namespace", Hard, Crash, false, "The feed uses a default XML namespace, so Element(\"title\") without the namespace finds nothing and returns null.",
                log => log.Handle(Files, "Reading feed {FeedId} failed", () => files.Title("<feed xmlns=\"http://www.w3.org/2005/Atom\"><title>Cups</title></feed>"), 4014)),
            new("file-wrong-encoding", Hard, Crash, true, "The file is not UTF-8: it is saved in an older encoding such as Windows-1252, where 'é' is the single byte E9.",
                log => log.Handle(Files, "Decoding upload {UploadId} failed", () => files.Decode([0x43, 0x61, 0x66, 0xE9, 0x20, 0x31]), 4015)),
            new("file-enum-language", Easy, Crash, true, "The day is written in German ('Montag'), and Day knows only the English names.",
                log => log.Handle(Files, "Reading the delivery day of supplier {SupplierId} failed", () => files.Day("Montag"), 4016)),
            new("file-path-escape", Medium, Expected, true, "The uploaded file name contains '..' and would leave the upload folder, so the app refuses it on purpose.",
                log => log.Optional(Files, "Upload {UploadId} refused", () => files.SafeName("../../appsettings.json"), 4017)),
            new("file-stream-closed", Hard, Crash, false, "ReadTwice disposes the first StreamReader, which also closes the stream it reads from, and then reads the same stream again.",
                log => log.Handle(Files, "Reading upload {UploadId} failed", () => files.ReadTwice(), 4018)),
            new("feed-quantity-text", Medium, Crash, true, "The feed sends quantity as text (\"5\") instead of a number.",
                log => log.Handle(Files, "Reading the quantity from feed {FeedId} failed", () => new Feed().Quantity("""{"quantity":"5"}"""), 4019)),
            new("import-rows-skipped", Medium, Handled, true, "42 rows have no price, because the supplier left the price of discontinued products empty, so the import skipped them.",
                log =>
                {
                    log.Info(Job, "Import {ImportId}: {Count} rows have status 'discontinued' and an empty price", 4020, 42);
                    log.Warn(Job, null, "Import {ImportId}: {Count} of {Total} rows skipped", 4020, 42, 1200);
                }),
        ];
    }
}
