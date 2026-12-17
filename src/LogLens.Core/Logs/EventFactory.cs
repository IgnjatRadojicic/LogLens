using System.Globalization;
using LogLens.Core.Exceptions;

namespace LogLens.Core.Logs;

/// <summary>The steps every format shares once it has cut out one event: split message from exception, parse both.</summary>
public sealed class EventFactory(ExceptionParser parser)
{
    /// <summary>
    /// For text formats: <paramref name="body"/> is the event's text after its header, message first, then the
    /// exception from the first line that starts one.
    /// </summary>
    public LogEvent FromLines(int lineNumber, DateTimeOffset? timestamp, LogSeverity? level, string? category, IReadOnlyList<string> body)
    {
        var exceptionStart = -1;
        for (var i = 0; i < body.Count; i++)
        {
            if (ExceptionParser.LooksLikeExceptionStart(body[i]))
            {
                exceptionStart = i;
                break;
            }
        }

        var messageLines = exceptionStart < 0 ? body : body.Take(exceptionStart);
        var message = string.Join('\n', messageLines.Select(line => line.Trim())).Trim('\n');
        var exception = exceptionStart < 0 ? null : parser.Parse(body.Skip(exceptionStart));
        return new LogEvent(lineNumber, timestamp, level, category, message, exception);
    }

    /// <summary>For JSON formats, where message and exception are separate fields.</summary>
    public LogEvent FromFields(int lineNumber, DateTimeOffset? timestamp, LogSeverity? level, string? category, string message, string? exceptionText)
    {
        var exception = string.IsNullOrWhiteSpace(exceptionText) ? null : parser.Parse(exceptionText);
        return new LogEvent(lineNumber, timestamp, level, category, message, exception);
    }

    /// <summary>
    /// Best-effort timestamp parsing; times without an offset are taken as the machine's local time. A time of day
    /// without a date (AddSimpleConsole with <c>TimestampFormat = "HH:mm:ss "</c>) is null: parsing would give it
    /// today's date, wrong for an older log and out of order across midnight.
    /// </summary>
    public static DateTimeOffset? ParseTimestamp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        return HasDate(text) && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var value)
            ? value
            : null;
    }

    /// <summary>
    /// Whether the text names a day. DateTimeOffset parsing cannot say (it does not allow NoCurrentDateDefault), so
    /// the text is parsed as a DateTime that, without a date, falls on 1 January of year 1 instead of today.
    /// </summary>
    private static bool HasDate(string text) =>
        DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var parsed)
        && parsed.Year > 1;
}
