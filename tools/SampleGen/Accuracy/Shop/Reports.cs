using System.Globalization;
using System.Text.Json;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Reports;

internal sealed record Sale(string Region, decimal Amount, DateTime Day);

internal sealed class Node
{
    public string Name { get; init; } = "";

    public Node? Parent { get; set; }

    public List<Node> Children { get; } = [];
}

internal sealed class SalesReport
{
    private readonly IReadOnlyList<Sale> _sales = [new("North", 120m, new(2026, 11, 3)), new("South", 80m, new(2026, 11, 9))];

    public decimal Growth(decimal now, decimal before) => (now - before) / before;

    public decimal Average(string region) => _sales.Where(s => s.Region == region).Average(s => s.Amount);

    public decimal Best(int year) => _sales.Where(s => s.Day.Year == year).Max(s => s.Amount);

    public Sale ByRank(int rank) => _sales[rank];

    public Sale Last(string region) => _sales.Last(s => s.Region == region);

    public string Percent(int part, int total) => (part * 100 / total).ToString(CultureInfo.InvariantCulture);

    public string Cell(object value) => ((string)value).Trim();

    public void AddNote(string note) => ((ICollection<Sale>)_sales).Add(new(note, 0, default));

    public string Format(decimal amount, string culture) => amount.ToString("C", new CultureInfo(culture, useUserOverride: false));

    public string ShortName(string name, int length) => name.Remove(length);

    public string Bar(int width) => new('#', width);

    public string Tree(Node root) => JsonSerializer.Serialize(root);

    public int[] Buckets(int count) => new int[count];
}

internal sealed class ReportCache
{
    private readonly Dictionary<string, object> _items = [];

    public void Set(string key, object value) => _items[key] = value;

    public SalesReport Report(string key) => (SalesReport)_items[key];

    public Lazy<int> Totals { get; } = new(() => throw new InvalidDataException("The totals file has no rows."));
}

/// <summary>A cache server that fails as told.</summary>
internal sealed class RemoteCache(Exception failure)
{
    public string Get(string key) => throw (key.Length > 0 ? failure : new ArgumentException("No key.", nameof(key)));
}

/// <summary>StackExchange.Redis' exception, so the sample generator needs no Redis package.</summary>
internal sealed class RedisException(string message) : Exception(message);

internal static class ReportEndpoints
{
    private const string Api = "Shop.Reports.ReportsController";
    private const string Cache = "Shop.Reports.RemoteCache";

    public static IEnumerable<Problem> Map()
    {
        var report = new SalesReport();
        return
        [
            new("report-growth-zero", Medium, Crash, true, "The shop sold nothing in the month before, so Growth divides by zero.",
                log =>
                {
                    log.Info(Api, "Report {ReportId}: sales {Now}, month before {Before}", 8001, 420m, 0m);
                    log.Handle(Api, "Report {ReportId} failed", () => report.Growth(420m, 0m), 8001);
                }),
            new("report-empty-average", Medium, Crash, true, "There are no sales in the region West, and Average over no rows throws.",
                log => log.Handle(Api, "Average for region {Region} failed", () => report.Average("West"), "West")),
            new("report-empty-year", Medium, Crash, true, "There are no sales in 2019, and Max over no rows throws.",
                log => log.Handle(Api, "Best sale of {Year} failed", () => report.Best(2019), 2019)),
            new("report-rank-from-one", Hard, Crash, false, "Ranks start at 1 for the user but the list starts at 0, so rank 2 of 2 reads past the end.",
                log => log.Handle(Api, "GET /reports/sales/rank/{Rank} failed", () => report.ByRank(2), 2)),
            new("report-region-case", Hard, Crash, false, "The region is stored as 'North', and Last compares it case-sensitively with 'north'.",
                log => log.Handle(Api, "Last sale in region {Region} failed", () => report.Last("north"), "north")),
            new("report-percent-of-nothing", Medium, Crash, true, "The total is 0, and Percent divides by it.",
                log => log.Handle(Api, "Share of returns failed: {Part} of {Total}", () => report.Percent(0, 0), 0, 0)),
            new("report-cell-number", Medium, Crash, true, "The cell holds a whole number (Int32), and Cell casts it to a string.",
                log => log.Handle(Api, "Exporting report {ReportId} failed", () => report.Cell(42), 8007)),
            new("report-read-only", Medium, Crash, true, "AddNote tries to add to a list that is read-only or of fixed size.",
                log => log.Handle(Api, "Adding a note to report {ReportId} failed", () => report.AddNote("checked"), 8008)),
            new("report-unknown-culture", Easy, Crash, true, "'serbian' is not a valid culture name; it should be a code such as sr-Latn-RS.",
                log => log.Handle(Api, "Formatting report {ReportId} failed", () => report.Format(12.5m, "serbian"), 8009)),
            new("report-short-name", Medium, Crash, false, "The name 'Cap' is shorter than the 10 characters that ShortName cuts it to, and Remove needs the position to exist.",
                log => log.Handle(Api, "Exporting report {ReportId} failed", () => report.ShortName("Cap", 10), 8010)),
            new("report-negative-bar", Hard, Crash, false, "The month had more returns than sales, so the bar's width came out negative (-4).",
                log => log.Handle(Api, "Drawing the chart of report {ReportId} failed", () => report.Bar(-4), 8011)),
            new("report-json-cycle", Medium, Crash, true, "Each category points to its parent and its children, so turning the tree into JSON goes round in circles.",
                log => log.Handle(Api, "GET /reports/categories failed", () => report.Tree(Family()))),
            new("report-bucket-count", Hard, Crash, false, "The bucket count is computed from a start date that lies after the end date, so it is negative (-30).",
                log => log.Handle(Api, "Grouping report {ReportId} by day failed", () => report.Buckets((new DateTime(2026, 11, 1) - new DateTime(2026, 12, 1)).Days), 8013)),
            new("cache-wrong-type", Hard, Crash, true, "Another part of the app stored a plain string under the same cache key 'sales', and Report casts it to SalesReport.",
                log => log.Handle(Api, "Reading '{Key}' from the cache failed", () =>
                {
                    var cache = new ReportCache();
                    cache.Set("sales", "2026-11");
                    cache.Report("sales");
                }, "sales")),
            new("cache-key-missing", Medium, Crash, true, "Nothing is stored under the key 'sales-2026-12' (never filled or removed), and Report reads it without checking.",
                log => log.Handle(Api, "Reading report {ReportId} from the cache failed", () => new ReportCache().Report("sales-2026-12"), 8015)),
            new("cache-lazy-failed", Hard, Crash, true, "The totals file has no rows, so the totals could not be computed.",
                log => log.Handle(Api, "Reading the totals for report {ReportId} failed", () => _ = new ReportCache().Totals.Value.ToString(CultureInfo.InvariantCulture), 8016)),
            new("cache-redis-down", Easy, Crash, true, "No Redis server answers at cache:6379.",
                log => log.Handle(Cache, "Reading key {Key} failed",
                    () => new RemoteCache(new RedisException("It was not possible to connect to the redis server(s) cache:6379. UnableToConnect, command=GET")).Get("report:8017"), "report:8017")),
            new("cache-redis-memory", Medium, Crash, true, "Redis has reached its maxmemory limit and may not remove old keys (noeviction), so it refuses writes.",
                log => log.Handle(Cache, "Storing key {Key} failed",
                    () => new RemoteCache(new RedisException("OOM command not allowed when used memory > 'maxmemory', maxmemory-policy is noeviction")).Get("report:8018"), "report:8018")),
            new("cache-miss-storm", Hard, Handled, true, "The shared report expired and 214 requests computed it at the same time, which took 9 seconds.",
                log =>
                {
                    log.Info(Cache, "Entry {EntryId} expired, {Count} requests are computing it now", 8019, 214);
                    log.Warn(Cache, null, "Entry {EntryId} took {Seconds} s to compute", 8019, 9);
                }),
            new("report-too-many-rows", Easy, Expected, true, "The export has 250,000 rows, more than the 100,000 the app allows, so it is refused on purpose.",
                log => log.Warn(Api, null, "Export {ExportId} refused: {Rows} rows, the limit is {Limit}", 8020, 250000, 100000)),
        ];
    }

    private static Node Family()
    {
        var parent = new Node { Name = "Kitchen" };
        parent.Children.Add(new() { Name = "Mugs", Parent = parent });
        return parent;
    }
}
