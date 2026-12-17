using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// ILogger's systemd console formatter (AddSystemdConsole): one line per event, syslog priority first:
/// <code>&lt;3&gt;SampleApp.Users.AuthController[0] Registering user ana@example.com failed Microsoft.EntityFrameworkCore.DbUpdateException: ...  ---&gt; ...    at ...</code>
/// The formatter writes every line break of the message and exception as one space, so the exception's lines
/// are rebuilt from the spacing: lines that were indented leave runs of two or more spaces.
/// </summary>
/// <remarks>Lossy where the original text was: a blank line inside a message (Postgres DETAIL) cannot be recovered.</remarks>
public sealed partial class ILoggerSystemdFormat(EventFactory events) : HeaderLineFormat(events)
{
    public override string Name => "ilogger-systemd";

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
            LevelNames.FromSyslogPriority(int.Parse(match.Groups["priority"].Value)),
            match.Groups["category"].Value,
            Unflatten(match.Groups["rest"].Value))
        {
            EventId = int.TryParse(
                match.Groups["eventId"].ValueSpan, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var eventId)
                ? eventId
                : null,
        };
        return true;
    }

    /// <summary>Turns the one-line event text back into lines: message, then the exception's lines.</summary>
    internal static IReadOnlyList<string> Unflatten(string text)
    {
        // Lines that were not indented were joined with a single space: put their break back first.
        text = UnindentedMarkersRegex().Replace(text, "\n$1");
        var lines = LineBreakRegex().Split(text).Where(line => line.Length > 0).ToList();

        // The message and the exception's first line were joined with a single space too.
        if (lines.Count > 0)
        {
            var start = ExceptionStartRegex().Match(lines[0]);
            if (start.Success && start.Index > 0)
            {
                lines.Insert(1, lines[0][start.Index..]);
                lines[0] = lines[0][..start.Index].TrimEnd();
            }
        }

        return lines;
    }

    [GeneratedRegex(@"^<(?<priority>[0-7])>(?<category>[^\s\[\]]+)\[(?<eventId>\d+)\](?: (?<rest>.*))?$")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@" (--- End of stack trace from previous location|File name: ')")]
    private static partial Regex UnindentedMarkersRegex();

    [GeneratedRegex(@"\n| {2,}")]
    private static partial Regex LineBreakRegex();

    // A word that starts an exception header ("Ns.SomeException:" or "Ns.SomeException (0x80004005):"), after a space.
    [GeneratedRegex(@"(?<= )[A-Za-z_][\w`+]*(?:\.[A-Za-z_][\w`+]*)*Exception(?: \(0x[0-9A-Fa-f]{1,8}\))?:")]
    private static partial Regex ExceptionStartRegex();
}
