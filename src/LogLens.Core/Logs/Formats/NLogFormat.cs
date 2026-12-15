using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// NLog's default layout, <c>${longdate}|${level:uppercase=true}|${logger}|${message:withexception=true}</c>:
/// <code>
/// 2026-12-15 16:34:34.0247|ERROR|SampleApp.Configuration.SettingsLoader|Settings could not be loaded|System.InvalidOperationException: ...
///  ---&gt; System.IO.FileNotFoundException: ...
/// </code>
/// The exception starts on the header line after a <c>|</c>; its remaining lines follow.
/// </summary>
public sealed partial class NLogFormat(EventFactory events) : HeaderLineFormat(events)
{
    public override string Name => "nlog";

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
            SplitMessageAndException(match.Groups["message"].Value));
        return true;
    }

    /// <summary>The message may contain '|' itself, so the split is at the first '|' that an exception follows.</summary>
    internal static IReadOnlyList<string> SplitMessageAndException(string text)
    {
        for (var bar = text.IndexOf('|'); bar >= 0; bar = text.IndexOf('|', bar + 1))
        {
            if (ExceptionParser.LooksLikeExceptionStart(text[(bar + 1)..]))
            {
                return [text[..bar], text[(bar + 1)..]];
            }
        }

        return [text];
    }

    [GeneratedRegex(@"^(?<ts>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d+)\|(?<level>TRACE|DEBUG|INFO|WARN|ERROR|FATAL)\|(?<category>[^|]*)\|(?<message>.*)$")]
    private static partial Regex HeaderRegex();
}
