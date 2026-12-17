using LogLens.Core.Exceptions;
using LogLens.Core.Logs.Formats;

namespace LogLens.Core.Logs;

/// <summary>Entry point for reading logs: picks the format (detected or named) and reads events with their context.</summary>
public sealed class LogReader
{
    /// <summary>How many non-blank lines detection looks at.</summary>
    public const int DetectionSampleSize = 50;

    /// <summary>
    /// How many earlier events go into <see cref="LogEvent.ContextBefore"/>. More than the prompt shows: requests run
    /// side by side, so the lines that belong to a failure (those with its order id, GUID, email...) may be further
    /// back, and the prompt picks those.
    /// </summary>
    public const int ContextSize = 15;

    public LogReader(ExceptionParser? parser = null)
    {
        parser ??= new ExceptionParser();
        var events = new EventFactory(parser);
        Formats =
        [
            new ILoggerSimpleFormat(events),
            new ILoggerJsonFormat(events),
            new ILoggerSystemdFormat(events),
            new SerilogTextFormat(events),
            new SerilogConsoleFormat(events),
            new SerilogCompactJsonFormat(events),
            new NLogFormat(events),
        ];
        Fallback = new FallbackFormat(parser);
    }

    /// <summary>The known formats, in the order detection breaks ties.</summary>
    public IReadOnlyList<ILogFormat> Formats { get; }

    public ILogFormat Fallback { get; }

    /// <summary>Reads a file; <paramref name="formatName"/> overrides detection (the CLI's <c>--format</c>).</summary>
    public LogReadResult ReadFile(string path, string? formatName = null)
    {
        var format = formatName is null ? Detect(ReadSharedLines(path)) : GetFormat(formatName);
        return new LogReadResult(format, WithContext(format.Read(ReadSharedLines(path))));
    }

    /// <summary>
    /// The file's lines, read lazily, the file opened anew for each enumeration. It is shared for writing and deleting:
    /// File.ReadLines is not, so it fails on a log the app is still writing (Serilog's file sink keeps the file open)
    /// and would keep the app from rolling it to a new file.
    /// </summary>
    internal static IEnumerable<string> ReadSharedLines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream); // UTF-8 unless a byte order mark says otherwise, as File.ReadLines
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>Reads lines already in memory (stdin, tests).</summary>
    public LogReadResult ReadLines(IReadOnlyList<string> lines, string? formatName = null)
    {
        var format = formatName is null ? Detect(lines) : GetFormat(formatName);
        return new LogReadResult(format, WithContext(format.Read(lines)));
    }

    /// <summary>
    /// The format whose event-start pattern matches the most of the first <see cref="DetectionSampleSize"/>
    /// non-blank lines; the fallback when none matches any.
    /// </summary>
    public ILogFormat Detect(IEnumerable<string> lines)
    {
        var sample = lines.Where(line => !string.IsNullOrWhiteSpace(line)).Take(DetectionSampleSize).ToList();
        var best = Formats
            .Select(format => (Format: format, Matches: sample.Count(format.IsEventStart)))
            .MaxBy(candidate => candidate.Matches);
        return best.Matches > 0 ? best.Format : Fallback;
    }

    public ILogFormat GetFormat(string name) =>
        Formats.Append(Fallback).FirstOrDefault(format => format.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException(
            $"Unknown log format '{name}'. Known: {string.Join(", ", Formats.Append(Fallback).Select(f => f.Name))}.",
            nameof(name));

    /// <summary>
    /// Gives each event that will be grouped (an exception, or Warning and above) the <see cref="ContextSize"/> events
    /// before it, one line each. Events that already carry context (the fallback reader sets its own) are left alone.
    /// </summary>
    public static IEnumerable<LogEvent> WithContext(IEnumerable<LogEvent> events)
    {
        var recent = new Queue<string>();
        foreach (var logEvent in events)
        {
            var needsContext = logEvent.Exception is not null || logEvent.Level >= LogSeverity.Warning;
            yield return needsContext && logEvent.ContextBefore.Count == 0
                ? logEvent with { ContextBefore = recent.ToArray() }
                : logEvent;

            recent.Enqueue(Summarize(logEvent));
            if (recent.Count > ContextSize)
            {
                recent.Dequeue();
            }
        }
    }

    /// <summary>One line for an event: "Warning SampleApp.Orders.CustomerRepository: Customer lookup returned no rows".</summary>
    public static string Summarize(LogEvent logEvent)
    {
        var firstLine = logEvent.Message.Split('\n')[0];
        var level = logEvent.Level?.ToString();
        var prefix = string.Join(' ', new[] { level, logEvent.Category }.Where(part => !string.IsNullOrEmpty(part)));
        return prefix.Length > 0 ? $"{prefix}: {firstLine}" : firstLine;
    }
}

/// <param name="Format">The format used (detected or named); <c>fallback</c> means no reader recognised the file.</param>
/// <param name="Events">The events, read lazily as they are enumerated.</param>
public sealed record LogReadResult(ILogFormat Format, IEnumerable<LogEvent> Events);
