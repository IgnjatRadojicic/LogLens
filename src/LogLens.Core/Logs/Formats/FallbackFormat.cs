using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// For layouts no reader knows (custom Serilog or NLog templates, pasted text). It cannot tell where events start,
/// so it only finds exceptions: each exception becomes an event, the line before it serves as its message, and the
/// level is guessed from a level word on that line. Timestamp and category stay empty.
/// </summary>
/// <remarks>
/// An exception ends at the first line that looks like the start of a new log line (a timestamp, a level word,
/// <c>[</c>, <c>{</c>, <c>&lt;n&gt;</c>) or at a new exception start. Without that rule an exception with no
/// frames would swallow the log lines after it.
/// </remarks>
public sealed partial class FallbackFormat(ExceptionParser parser) : ILogFormat
{
    private const int ContextSize = 5;

    public string Name => "fallback";

    /// <summary>Never wins detection; it is used when no other format matches.</summary>
    public bool IsEventStart(string line) => false;

    public IEnumerable<LogEvent> Read(IEnumerable<string> lines)
    {
        var recent = new Queue<string>();
        List<string>? exceptionLines = null;
        var startLine = 0;
        string? lineBefore = null;
        IReadOnlyList<string> contextBefore = [];
        var lineNumber = 0;

        foreach (var line in lines)
        {
            lineNumber++;
            var startsException = ExceptionParser.LooksLikeExceptionStart(line);

            if (exceptionLines is not null)
            {
                if (!startsException && !LooksLikeNewLogLine(line))
                {
                    exceptionLines.Add(line);
                    continue;
                }

                yield return Create(startLine, lineBefore, exceptionLines, contextBefore);
                exceptionLines = null;
            }

            if (startsException)
            {
                startLine = lineNumber;
                exceptionLines = [line];
                contextBefore = recent.ToArray();
                continue;
            }

            if (!string.IsNullOrWhiteSpace(line))
            {
                lineBefore = line.Trim();
                recent.Enqueue(lineBefore);
                if (recent.Count > ContextSize)
                {
                    recent.Dequeue();
                }
            }
        }

        if (exceptionLines is not null)
        {
            yield return Create(startLine, lineBefore, exceptionLines, contextBefore);
        }
    }

    private LogEvent Create(int startLine, string? lineBefore, List<string> exceptionLines, IReadOnlyList<string> contextBefore)
    {
        var level = lineBefore is null ? null : LevelNames.Parse(LevelWordRegex().Match(lineBefore).Value);
        return new LogEvent(startLine, Timestamp: null, level, Category: null, lineBefore ?? "", parser.Parse(exceptionLines))
        {
            ContextBefore = contextBefore,
        };
    }

    /// <summary>True for lines that start like a log event in most layouts. Only checked at column 0.</summary>
    internal static bool LooksLikeNewLogLine(string line) => NewLogLineRegex().IsMatch(line);

    // 12:00:01 / 2026-12-15 / 15.12.2026, [, {, <6>, or a level word at the start of the line.
    [GeneratedRegex(@"^(?:\d{1,4}[-/.:]\d|\[|\{|<\d>|(?:trce|dbug|info|warn|fail|crit|TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|Verbose|Debug|Information|Warning|Error|Fatal|Critical)\b)")]
    private static partial Regex NewLogLineRegex();

    [GeneratedRegex(@"\b(?:Verbose|Trace|Debug|Information|Info|Warning|Warn|Error|Fatal|Critical|VRB|DBG|INF|WRN|ERR|FTL|TRACE|DEBUG|INFO|WARN|ERROR|FATAL|trce|dbug|info|warn|fail|crit)\b")]
    private static partial Regex LevelWordRegex();
}
