// Writes LogLens's sample logs: the same fake-app scenario through every supported logging library and format.
// Usage (from the repo root): dotnet run --project tools/SampleGen -- tests/samples
// The accuracy test's logs:   dotnet run --project tools/SampleGen -- accuracy tests/accuracy

using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using SampleGen;
using SampleGen.Accuracy;
using Serilog.Formatting.Compact;

if (args is ["accuracy", var folder])
{
    return AccuracyLogs.Write(folder, AccuracyProblems.All);
}

var outDir = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine("tests", "samples"));
Directory.CreateDirectory(outDir);

var runs = new List<(string File, CountingLog Log)>();

void Write(string file, Action<string, Action<ISampleLog>> writer)
{
    var path = Path.Combine(outDir, file);
    CountingLog? counter = null;
    writer(path, log =>
    {
        counter = new CountingLog(log);
        Scenario.Run(counter);
    });
    runs.Add((file, counter!));
    Console.WriteLine($"  {file,-24} {counter!.Events} events, {counter.Exceptions.Count} with an exception");
}

Console.WriteLine($"Writing samples to {outDir}");

// ILogger (Microsoft.Extensions.Logging) console formatters, default options apart from colours.
// The simple formatter with no timestamp is what a default ASP.NET Core app writes (Plantitask).
Write("ilogger-simple.log", (path, scenario) => MelSampleLog.WriteFile(path,
    b => b.AddSimpleConsole(o => o.ColorBehavior = LoggerColorBehavior.Disabled), scenario));
// The same with TimestampFormat set, as Plantitask now has it in appsettings.json.
Write("ilogger-simple-timestamps.log", (path, scenario) => MelSampleLog.WriteFile(path,
    b => b.AddSimpleConsole(o =>
    {
        o.ColorBehavior = LoggerColorBehavior.Disabled;
        o.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz ";
    }), scenario));
Write("ilogger-json.log", (path, scenario) => MelSampleLog.WriteFile(path, b => b.AddJsonConsole(), scenario));
Write("ilogger-systemd.log", (path, scenario) => MelSampleLog.WriteFile(path, b => b.AddSystemdConsole(), scenario));

// Serilog: default file template, compact JSON (CLEF), and a custom template for LogLens's fallback parser.
Write("serilog.log", (path, scenario) => SerilogSampleLog.WriteText(path, scenario));
Write("serilog-compact.clef", (path, scenario) => SerilogSampleLog.WriteJson(path, new CompactJsonFormatter(), scenario));
// Serilog's console sink default template, written through the file sink so SampleGen needs no console package.
Write("serilog-console.log", (path, scenario) => SerilogSampleLog.WriteText(path, scenario,
    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}"));
Write("serilog-custom.log",(path, scenario) => SerilogSampleLog.WriteText(path, scenario,
    outputTemplate: "{Timestamp:HH:mm:ss} {Level} | {SourceContext} | {Message:lj}{NewLine}{Exception}"));

// NLog: default layout.
Write("nlog.log", (path, scenario) => NLogSampleLog.WriteFile(path, scenario));

// A bare exception, as someone would paste it into `loglens explain`.
var first = runs[0].Log;
var asyncException = first.Exceptions.First(e => e is HttpRequestException);
File.WriteAllText(Path.Combine(outDir, "plain-exception.txt"), asyncException.ToString() + Environment.NewLine);
Console.WriteLine("  plain-exception.txt");

// Exception parser fixtures: each distinct exception as plain text, with its true values from the object.
var exceptionsDir = Path.Combine(outDir, "exceptions");
Directory.CreateDirectory(exceptionsDir);
var fixtures = first.Exceptions
    .GroupBy(e => e.GetType())
    .Select((group, index) =>
    {
        var exception = group.First();
        var file = $"{index + 1:00}-{exception.GetType().Name}.txt";
        File.WriteAllText(Path.Combine(exceptionsDir, file), exception.ToString() + Environment.NewLine);
        return new { file, exception = GroundTruth.Describe(exception) };
    })
    .ToList();
File.WriteAllText(Path.Combine(exceptionsDir, "expected.json"),
    JsonSerializer.Serialize(fixtures, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }) + Environment.NewLine);
Console.WriteLine($"  exceptions/ ({fixtures.Count} fixtures + expected.json)");

// Every format ran the same scenario, so the counts must match before they become the expected results.
if (runs.Any(r => r.Log.Events != first.Events || r.Log.Exceptions.Count != first.Exceptions.Count))
{
    Console.Error.WriteLine("Formats logged different counts; expected.json not written.");
    return 1;
}

var expected = new
{
    events = first.Events,
    eventsWithException = first.Exceptions.Count,
    byLevel = first.ByLevel,
    byExceptionType = first.ByExceptionType,
    distinctProblems = Scenario.DistinctProblems,
    files = runs.Select(r => r.File).Append("plain-exception.txt"),
};
File.WriteAllText(Path.Combine(outDir, "expected.json"),
    JsonSerializer.Serialize(expected, new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
Console.WriteLine("  expected.json");
return 0;
