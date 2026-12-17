using System.Globalization;
using System.Text.RegularExpressions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// ASP.NET Core's default console output (AddSimpleConsole), what Plantitask writes:
/// <code>
/// [optional timestamp ]fail: SampleApp.Orders.OrdersController[0]
///       Calculating the total for order 1042 failed
///       System.NullReferenceException: ...
/// </code>
/// The message and exception follow on lines indented by 6 spaces. With SingleLine = true the message is on the
/// header line instead. The timestamp is whatever TimestampFormat says, so anything before the level word counts.
/// </summary>
public sealed partial class ILoggerSimpleFormat(EventFactory events) : HeaderLineFormat(events)
{
    public override string Name => "ilogger-simple";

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
            match.Groups["category"].Value,
            match.Groups["message"].Success ? [match.Groups["message"].Value] : [])
        {
            EventId = int.TryParse(match.Groups["eventId"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var eventId) ? eventId : null,
        };
        return true;
    }

    // The timestamp must not start with a space, so the indented message lines never match.
    [GeneratedRegex(@"^(?:(?<ts>\S.*?) )?(?<level>trce|dbug|info|warn|fail|crit): (?<category>[^\s\[\]]+)\[(?<eventId>\d+)\](?: (?<message>.*))?$")]
    private static partial Regex HeaderRegex();
}
