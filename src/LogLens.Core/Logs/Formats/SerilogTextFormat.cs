using System.Text.RegularExpressions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// Serilog's default text template (console and file sinks):
/// <code>
/// 2026-12-15 16:34:33.934 +01:00 [ERR] Settings could not be loaded, falling back to defaults
/// System.InvalidOperationException: ...
/// </code>
/// The default template has no logger category. Custom templates go to the fallback reader.
/// </summary>
public sealed partial class SerilogTextFormat(EventFactory events) : HeaderLineFormat(events)
{
    public override string Name => "serilog-text";

    protected override bool TryReadHeader(string line, out EventHeader header)
    {
        var match = HeaderRegex().Match(line);
        if (!match.Success)
        {
            header = null!;
            return false;
        }

        header = new EventHeader(
            EventFactory.ParseTimestamp(match.Groups["ts"].Value),
            LevelNames.Parse(match.Groups["level"].Value),
            Category: null,
            [match.Groups["message"].Value]);
        return true;
    }

    // File sink default: {Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz}; console default: {Timestamp:HH:mm:ss} in brackets
    // is a different layout and is left to the fallback.
    [GeneratedRegex(@"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}(?:\.\d+)?(?: ?(?:[+-]\d{2}:?\d{2}|Z))?) \[(?<level>VRB|DBG|INF|WRN|ERR|FTL)\] (?<message>.*)$")]
    private static partial Regex HeaderRegex();
}
