using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;

namespace LogLens.Core.Logs.Formats;

/// <summary>
/// For layouts no reader knows (custom Serilog or NLog templates, pasted text). It cannot tell where events start,
/// so it only finds what grouping needs:
/// <list type="bullet">
/// <item>each exception becomes an event, the line before it serves as its message, and the level is guessed from a
/// level word on that line;</item>
/// <item>each line whose level word says Warning, Error or Critical, and that no exception follows, becomes an event
/// of its own: a failure logged without an exception (the Result pattern).</item>
/// </list>
/// Timestamp and category stay empty; the whole line is the message.
/// </summary>
/// <remarks>
/// An exception ends at the first line that looks like the start of a new log line (a timestamp, a level word,
/// <c>[</c>, <c>{</c>, <c>&lt;n&gt;</c>) or at a new exception start. Without that rule an exception with no
/// frames would swallow the log lines after it.
/// <para>
/// A level word only counts within the first <see cref="LevelWordReach"/> characters, where layouts put the level,
/// and only the first one: "Information | Retrying after error" stays Information.
/// </para>
/// </remarks>
public sealed partial class FallbackFormat(ExceptionParser parser) : ILogFormat
{
    private const int ContextSize = LogReader.ContextSize;

    /// <summary>How far into a line a level word may start and still be the line's level.</summary>
    public const int LevelWordReach = 40;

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

        // A Warning-or-above line waits here until the next non-blank line shows whether an exception follows it
        // (then the exception event takes the line as its message) or not (then the line is an event of its own).
        LogEvent? pending = null;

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
                lineBefore = null; // it was that exception's message: one right after it has none of its own
            }

            if (startsException)
            {
                pending = null;
                startLine = lineNumber;
                exceptionLines = [line];
                contextBefore = recent.ToArray();
                continue;
            }

            if (!string.IsNullOrWhiteSpace(line))
            {
                if (pending is not null)
                {
                    yield return pending;
                    pending = null;
                }

                lineBefore = line.Trim();
                if (LevelOf(lineBefore) >= LogSeverity.Warning)
                {
                    pending = new LogEvent(lineNumber, Timestamp: null, LevelOf(lineBefore), Category: null, lineBefore, Exception: null)
                    {
                        ContextBefore = recent.ToArray(),
                    };
                }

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

        if (pending is not null)
        {
            yield return pending;
        }
    }

    /// <summary>The level named by the first level word near the start of the line; null when there is none.</summary>
    internal static LogSeverity? LevelOf(string line)
    {
        var match = LevelWordRegex().Match(line);
        return match.Success && match.Index < LevelWordReach ? LevelNames.Parse(match.Value) : null;
    }

    private LogEvent Create(int startLine, string? lineBefore, List<string> exceptionLines, IReadOnlyList<string> contextBefore)
    {
        var level = lineBefore is null ? null : LevelOf(lineBefore);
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
