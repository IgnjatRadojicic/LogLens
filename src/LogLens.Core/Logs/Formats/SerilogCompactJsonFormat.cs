using System.Text.Json;
using System.Text.RegularExpressions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// Serilog's compact JSON (CLEF, Serilog.Formatting.Compact): one object per line with <c>@t</c> time,
/// <c>@mt</c> message template (or <c>@m</c> rendered message), <c>@l</c> level (left out for Information),
/// <c>@x</c> exception, and the template's properties as plain fields (SourceContext is the category).
/// </summary>
public sealed partial class SerilogCompactJsonFormat(EventFactory events) : ILogFormat
{
    public string Name => "serilog-compact-json";

    public bool IsEventStart(string line) => line.TrimStart().StartsWith("{\"@t\":", StringComparison.Ordinal);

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

            var message = JsonLines.String(json, "@m") ?? Render(JsonLines.String(json, "@mt") ?? "", json);
            yield return events.FromFields(
                lineNumber,
                EventFactory.ParseTimestamp(JsonLines.String(json, "@t")),
                LevelNames.Parse(JsonLines.String(json, "@l")) ?? LogSeverity.Information,
                JsonLines.String(json, "SourceContext"),
                message,
                JsonLines.String(json, "@x")) with { MessageTemplate = JsonLines.String(json, "@mt") };
        }
    }

    /// <summary>
    /// Fills a message template from the event's properties: <c>{OrderId}</c>, <c>{@Order}</c>, <c>{Total:N2}</c>
    /// become the property's value as written in the JSON (format strings are ignored). <c>{{</c> and <c>}}</c> are
    /// literal braces. Unknown properties stay as they are.
    /// </summary>
    internal static string Render(string template, JsonElement properties) =>
        HoleRegex().Replace(template, hole =>
        {
            if (hole.Value is "{{")
            {
                return "{";
            }

            if (hole.Value is "}}")
            {
                return "}";
            }

            if (!properties.TryGetProperty(hole.Groups["name"].Value, out var value))
            {
                return hole.Value;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString() ?? "",
                JsonValueKind.Null => "null",
                _ => value.GetRawText(),
            };
        });

    [GeneratedRegex(@"\{\{|\}\}|\{[@$]?(?<name>[A-Za-z0-9_]+)(?:,[^:}]*)?(?::[^}]*)?\}")]
    private static partial Regex HoleRegex();
}
