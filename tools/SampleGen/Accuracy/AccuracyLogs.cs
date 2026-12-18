using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;

namespace SampleGen.Accuracy;

/// <summary>Writes one log per new problem and the answer key (<c>key.json</c>) for the accuracy test.</summary>
public static class AccuracyLogs
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static int Write(string folder, IReadOnlyList<Problem> problems)
    {
        if (problems.GroupBy(p => p.Id).FirstOrDefault(g => g.Count() > 1) is { } twice)
        {
            Console.Error.WriteLine($"Two problems are called {twice.Key}.");
            return 1;
        }

        var logs = Path.Combine(folder, "logs");
        Directory.CreateDirectory(logs);
        for (var i = 0; i < problems.Count; i++)
        {
            // Both formats LogLens meets most, in turn: ASP.NET Core's console and Serilog's file.
            var path = Path.Combine(logs, problems[i].Id + ".log");
            if (File.Exists(path))
            {
                continue; // the stored answers belong to exactly this log; delete it to write it again
            }

            if (i % 2 == 0)
            {
                MelSampleLog.WriteFile(path, b => b.AddSimpleConsole(o =>
                {
                    o.ColorBehavior = LoggerColorBehavior.Disabled;
                    o.TimestampFormat = "yyyy-MM-dd HH:mm:ss.fff zzz ";
                }), problems[i].Run);
            }
            else
            {
                SerilogSampleLog.WriteText(path, problems[i].Run);
            }
        }

        var key = problems.Select(p => new { p.Id, p.Level, p.Kind, p.CauseInLog, p.Cause });
        File.WriteAllText(Path.Combine(folder, "key.json"), JsonSerializer.Serialize(key, Json) + Environment.NewLine);
        Console.WriteLine($"{problems.Count} problems written to {folder}");
        return 0;
    }
}
