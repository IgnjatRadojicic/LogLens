using System.Globalization;
using System.Text.RegularExpressions;

namespace LogLens.Core.Exceptions;

/// <summary>
/// Turns the text of one exception, as <see cref="Exception.ToString"/> writes it, into an <see cref="ExceptionInfo"/>.
/// </summary>
/// <remarks>
/// Every logger writes that text the same way, only indented differently (ILogger by 6 spaces, Serilog not at all),
/// so each line is trimmed and recognised by its content. The format readers only cut off their own line prefix.
/// Lines the parser does not recognise after the frames (for example the next log event) are ignored.
/// </remarks>
public sealed partial class ExceptionParser(InAppClassifier? classifier = null)
{
    private const string InnerMarker = "---> ";
    private const string AggregateInnerMarker = "---> (Inner Exception #";
    private const string AggregateInnerEnd = "<---";
    private const string EndOfInner = "--- End of inner exception stack trace ---";
    private const string AsyncBoundary = "--- End of stack trace from previous location";
    private const string DataHeader = "Exception data:";
    private const string FileNamePrefix = "File name: '";

    private readonly InAppClassifier _classifier = classifier ?? InAppClassifier.Default;

    /// <summary>
    /// True when the line starts an exception: a dotted type name ending in <c>Exception</c>, optionally an
    /// HRESULT like <c>(0x80004005)</c>, then <c>: message</c>. A heuristic: a log message shaped like that matches too.
    /// </summary>
    public static bool LooksLikeExceptionStart(string line) => TryParseHeader(line.Trim(), out _, out _);

    public ExceptionInfo? Parse(string text) => Parse(text.ReplaceLineEndings("\n").Split('\n'));

    /// <summary>Parses the first exception in <paramref name="lines"/>; null when the first non-blank line does not start one.</summary>
    public ExceptionInfo? Parse(IEnumerable<string> lines)
    {
        ParseState? state = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (state is null)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                if (!TryParseHeader(line, out var type, out var message))
                {
                    return null;
                }

                state = new ParseState(_classifier, new ExceptionBuilder(type, Nesting.Root, parent: null));
                state.AddMessage(message);
                continue;
            }

            state.Process(line);
        }

        return state?.Root.Build();
    }

    internal static bool TryParseHeader(string line, out string type, out string message)
    {
        var match = HeaderRegex().Match(line);
        type = match.Groups["type"].Value;
        message = match.Groups["message"].Value;
        if (!match.Success)
        {
            return false;
        }

        var lastSegment = type[(type.LastIndexOf('.') + 1)..];
        var hasMessagePart = match.Groups["colon"].Success;
        return lastSegment.EndsWith("Exception", StringComparison.Ordinal) && (hasMessagePart || type.Contains('.'));
    }

    private static bool TryParseFrame(string line, InAppClassifier classifier, out FrameInfo frame)
    {
        var match = FrameRegex().Match(line);
        if (!match.Success)
        {
            frame = null!;
            return false;
        }

        var method = match.Groups["method"].Value;
        frame = new FrameInfo(
            method,
            match.Groups["params"].Value,
            match.Groups["file"].Success ? match.Groups["file"].Value : null,
            int.TryParse(match.Groups["line"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var lineNumber) ? lineNumber : null,
            classifier.IsInApp(method));
        return true;
    }

    // "Npgsql.PostgresException (0x80004005): 23505: duplicate key..."; "Outer+NestedException: ..." for nested types.
    [GeneratedRegex(@"^(?<type>[A-Za-z_][\w`+]*(?:\.[A-Za-z_][\w`+]*)*)(?: \(0x[0-9A-Fa-f]{1,8}\))?(?<colon>:(?: (?<message>.*))?)?$")]
    private static partial Regex HeaderRegex();

    // "at Ns.Type.Method(String path) in /src/File.cs:line 32", or without " in ..." when there are no .pdb files.
    [GeneratedRegex(@"^at (?<method>[^(]+)\((?<params>.*?)\)(?: in (?<file>.+?):line (?<line>\d+))?$")]
    private static partial Regex FrameRegex();

    // "  SqlState: 23505" inside an "Exception data:" block.
    [GeneratedRegex(@"^(?<key>[A-Za-z][\w.]*):(?: (?<value>.*))?$")]
    private static partial Regex DataRegex();

    /// <summary>How an exception sits inside its parent, which decides the marker that closes it.</summary>
    private enum Nesting
    {
        Root,
        Inner,
        AggregateInner,
    }

    /// <summary>Which part of the current exception the lines are in; the same line can mean different things in each.</summary>
    private enum Section
    {
        Message,
        Frames,
        Data,

        /// <summary>The exception text has ended; the remaining lines are ignored.</summary>
        Done,
    }

    /// <summary>
    /// One exception while its lines are still arriving: a mutable tree node that collects the pieces, knows its
    /// parent so the parser can step back out, and turns into an immutable <see cref="ExceptionInfo"/> with Build.
    /// </summary>
    private sealed class ExceptionBuilder(string type, Nesting kind, ExceptionBuilder? parent)
    {
        public string Type { get; } = type;

        public Nesting Kind { get; } = kind;

        public ExceptionBuilder? Parent { get; } = parent;

        public List<string> MessageLines { get; } = [];

        public List<FrameInfo> Frames { get; } = [];

        public Dictionary<string, string> Data { get; } = [];

        public ExceptionBuilder? Inner { get; set; }

        public List<ExceptionBuilder> AggregateInners { get; } = [];

        public ExceptionInfo Build()
        {
            while (MessageLines.Count > 0 && MessageLines[^1].Length == 0)
            {
                MessageLines.RemoveAt(MessageLines.Count - 1);
            }

            return new ExceptionInfo(
                Type,
                string.Join('\n', MessageLines),
                Frames,
                Inner?.Build(),
                AggregateInners.Select(builder => builder.Build()).ToList(),
                Data);
        }
    }

    /// <summary>The state of one parse: which exception the lines belong to, and which part of it.</summary>
    private sealed class ParseState(InAppClassifier classifier, ExceptionBuilder root)
    {
        private ExceptionBuilder _current = root;
        private Section _section = Section.Message;

        public ExceptionBuilder Root { get; } = root;

        public void Process(string line)
        {
            if (_section == Section.Done)
            {
                return;
            }

            // The last line of an "(Inner Exception #n)" block ends with "<---".
            var closesAggregateInner = line.EndsWith(AggregateInnerEnd, StringComparison.Ordinal);
            if (closesAggregateInner)
            {
                line = line[..^AggregateInnerEnd.Length].TrimEnd();
            }

            ProcessContent(line);

            if (closesAggregateInner)
            {
                while (_current.Kind != Nesting.AggregateInner && _current.Parent is not null)
                {
                    _current = _current.Parent;
                }

                if (_current.Kind == Nesting.AggregateInner)
                {
                    _current = _current.Parent!;
                }

                _section = Section.Frames;
            }
        }

        /// <summary>Adds message text; splits off an inner exception written on the same line (older .NET did that).</summary>
        public void AddMessage(string text)
        {
            var marker = text.IndexOf(" " + InnerMarker, StringComparison.Ordinal);
            if (marker >= 0 && TryParseHeader(text[(marker + 1 + InnerMarker.Length)..], out var type, out var message))
            {
                _current.MessageLines.Add(text[..marker]);
                StartInner(type, message);
                return;
            }

            _current.MessageLines.Add(text);
        }

        private void ProcessContent(string line)
        {
            if (line.Length == 0)
            {
                if (_section == Section.Message)
                {
                    _current.MessageLines.Add("");
                }

                return;
            }

            if (line.StartsWith(AggregateInnerMarker, StringComparison.Ordinal))
            {
                var close = line.IndexOf(") ", StringComparison.Ordinal);
                if (close > 0 && TryParseHeader(line[(close + 2)..], out var type, out var message))
                {
                    var builder = new ExceptionBuilder(type, Nesting.AggregateInner, _current);
                    _current.AggregateInners.Add(builder);
                    Enter(builder, message);
                    return;
                }
            }

            if (line.StartsWith(InnerMarker, StringComparison.Ordinal)
                && TryParseHeader(line[InnerMarker.Length..], out var innerType, out var innerMessage))
            {
                StartInner(innerType, innerMessage);
                return;
            }

            if (line == EndOfInner)
            {
                if (_current.Kind == Nesting.Inner)
                {
                    _current = _current.Parent!;
                }

                _section = Section.Frames;
                return;
            }

            if (line.StartsWith(AsyncBoundary, StringComparison.Ordinal))
            {
                return;
            }

            if (line == DataHeader)
            {
                _section = Section.Data;
                return;
            }

            // A new exception after the outermost one's frames: the text is complete. EF Core writes the exception in
            // its message and the logger writes it again; the second copy's frames must not join the first's.
            if (_section == Section.Frames && _current == Root && TryParseHeader(line, out _, out _))
            {
                _section = Section.Done;
                return;
            }

            if (TryParseFrame(line, classifier, out var frame))
            {
                _current.Frames.Add(frame);
                _section = Section.Frames;
                return;
            }

            if (_section == Section.Data)
            {
                var data = DataRegex().Match(line);
                if (data.Success)
                {
                    _current.Data[data.Groups["key"].Value] = data.Groups["value"].Value;
                }

                return;
            }

            if (_section == Section.Message)
            {
                // FileNotFoundException / FileLoadException add "File name: '...'" after the message.
                if (line.StartsWith(FileNamePrefix, StringComparison.Ordinal) && line.EndsWith('\''))
                {
                    _current.Data["FileName"] = line[FileNamePrefix.Length..^1];
                    return;
                }

                AddMessage(line);
            }

            // Anything else after the frames is not part of the exception text.
        }

        private void StartInner(string type, string message)
        {
            var builder = new ExceptionBuilder(type, Nesting.Inner, _current);
            _current.Inner = builder;
            Enter(builder, message);
        }

        private void Enter(ExceptionBuilder builder, string message)
        {
            _current = builder;
            _section = Section.Message;
            AddMessage(message);
        }
    }
}
