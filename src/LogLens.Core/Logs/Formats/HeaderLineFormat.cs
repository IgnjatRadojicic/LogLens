namespace LogLens.Core.Logs.Formats;

/// <summary>
/// Base for text formats where a header line starts each event and the following lines (message, exception)
/// belong to it until the next header. A subclass only says what its header looks like.
/// </summary>
public abstract class HeaderLineFormat(EventFactory events) : ILogFormat
{
    public abstract string Name { get; }

    public bool IsEventStart(string line) => TryReadHeader(line, out _);

    public IEnumerable<LogEvent> Read(IEnumerable<string> lines)
    {
        EventHeader? current = null;
        var startLine = 0;
        var body = new List<string>();
        var lineNumber = 0;

        foreach (var line in lines)
        {
            lineNumber++;
            if (TryReadHeader(line, out var header))
            {
                if (current is not null)
                {
                    yield return Build(startLine, current, body);
                }

                current = header;
                startLine = lineNumber;
                body = [.. header.FirstLines];
            }
            else if (current is not null)
            {
                body.Add(line);
            }

            // Lines before the first header (a truncated event) are skipped.
        }

        if (current is not null)
        {
            yield return Build(startLine, current, body);
        }
    }

    private LogEvent Build(int startLine, EventHeader header, IReadOnlyList<string> body) =>
        events.FromLines(startLine, header.Timestamp, header.Level, header.Category, body) with { EventId = header.EventId };

    /// <summary>Recognises a header line and reads it; <see cref="EventHeader.FirstLines"/> is any text after the header on that line.</summary>
    protected abstract bool TryReadHeader(string line, out EventHeader header);
}

/// <param name="FirstLines">Event text that is on the header line itself: the message, sometimes the exception's first line.</param>
public sealed record EventHeader(DateTimeOffset? Timestamp, LogSeverity? Level, string? Category, IReadOnlyList<string> FirstLines)
{
    /// <summary>ILogger's event id, for the formats that write one in the header (<c>Category[1201]</c>).</summary>
    public int? EventId { get; init; }
}
