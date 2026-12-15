using System.Text.RegularExpressions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// Serilog's console sink default template, <c>[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}</c>:
/// <code>
/// [17:23:33 ERR] Settings could not be loaded, falling back to defaults
/// System.InvalidOperationException: ...
/// </code>
/// Like the file sink's default it has no category.
/// </summary>
/// <remarks>
/// The template writes only the time of day, no date, so <see cref="LogEvent.Timestamp"/> stays null rather than
/// guessing a date: a log that spans midnight or was written on another day would get wrong times.
/// </remarks>
public sealed partial class SerilogConsoleFormat(EventFactory events) : HeaderLineFormat(events)
{
    public override string Name => "serilog-console";

    protected override bool TryReadHeader(string line, out EventHeader header)
    {
        var match = HeaderRegex().Match(line);
        if (!match.Success)
        {
            header = null!;
            return false;
        }

        header = new EventHeader(
            Timestamp: null,
            LevelNames.Parse(match.Groups["level"].Value),
            Category: null,
            [match.Groups["message"].Value]);
        return true;
    }

    [GeneratedRegex(@"^\[(?<time>\d{2}:\d{2}:\d{2}) (?<level>VRB|DBG|INF|WRN|ERR|FTL)\] (?<message>.*)$")]
    private static partial Regex HeaderRegex();
}
