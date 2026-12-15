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

    /// <summary>Best-effort timestamp parsing; times without an offset are taken as the machine's local time.</summary>
    public static DateTimeOffset? ParseTimestamp(string? text) =>
        !string.IsNullOrWhiteSpace(text)
        && DateTimeOffset.TryParse(text.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var value)
            ? value
            : null;
}
