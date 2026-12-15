using System.Text.Json;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// ILogger's JSON console formatter (AddJsonConsole): one JSON object per line with
/// <c>LogLevel</c>, <c>Category</c>, <c>Message</c> (already rendered), optional <c>Exception</c> and <c>Timestamp</c>.
/// </summary>
public sealed class ILoggerJsonFormat(EventFactory events) : ILogFormat
{
    public string Name => "ilogger-json";

    public bool IsEventStart(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith('{')
            && trimmed.Contains("\"LogLevel\":", StringComparison.Ordinal)
            && trimmed.Contains("\"Category\":", StringComparison.Ordinal);
    }

    public IEnumerable<LogEvent> Read(IEnumerable<string> lines)
    {
        var lineNumber = 0;
        foreach (var line in lines)
        {
            lineNumber++;
            if (!IsEventStart(line) || !JsonLines.TryParse(line, out var json))
            {
                continue;
            }

            yield return events.FromFields(
                lineNumber,
                EventFactory.ParseTimestamp(JsonLines.String(json, "Timestamp")),
                LevelNames.Parse(JsonLines.String(json, "LogLevel")),
                JsonLines.String(json, "Category"),
                JsonLines.String(json, "Message") ?? "",
                JsonLines.String(json, "Exception")) with
            {
                EventId = json.TryGetProperty("EventId", out var eventId) && eventId.TryGetInt32(out var id) ? id : null,
                MessageTemplate = json.TryGetProperty("State", out var state) && state.ValueKind == JsonValueKind.Object
                    ? JsonLines.String(state, "{OriginalFormat}")
                    : null,
            };
        }
    }
}

/// <summary>Small helpers for one-object-per-line JSON logs.</summary>
internal static class JsonLines
{
    public static bool TryParse(string line, out JsonElement json)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            json = document.RootElement.Clone();
            return json.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            json = default;
            return false;
        }
    }

    public static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
