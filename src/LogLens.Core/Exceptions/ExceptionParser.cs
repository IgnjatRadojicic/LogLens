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
        Run? run = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (run is null)
            {
                if (line.Length == 0)
                {
                    continue;
                }

                if (!TryParseHeader(line, out var type, out var message))
                {
                    return null;
                }

                run = new Run(_classifier, new Node(type, NodeKind.Root, parent: null));
                run.AddMessage(message);
                continue;
            }

            run.Process(line);
        }

        return run?.Root.Build();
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

    private static bool TryParseFrame(string line, InAppClassifier classifier, out StackFrame frame)
    {
        var match = FrameRegex().Match(line);
        if (!match.Success)
        {
            frame = null!;
            return false;
        }

        var method = match.Groups["method"].Value;
        frame = new StackFrame(
            method,
            match.Groups["params"].Value,
            match.Groups["file"].Success ? match.Groups["file"].Value : null,
            match.Groups["line"].Success ? int.Parse(match.Groups["line"].Value) : null,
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

    private enum NodeKind
    {
        Root,
        Inner,
        AggregateInner,
    }

    private enum Section
    {
        Message,
        Frames,
        Data,
    }

    private sealed class Node(string type, NodeKind kind, Node? parent)
    {
        public string Type { get; } = type;

        public NodeKind Kind { get; } = kind;

        public Node? Parent { get; } = parent;

        public List<string> MessageLines { get; } = [];

        public List<StackFrame> Frames { get; } = [];

        public Dictionary<string, string> Data { get; } = [];

        public Node? Inner { get; set; }

        public List<Node> AggregateInners { get; } = [];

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
                AggregateInners.Select(node => node.Build()).ToList(),
                Data);
        }
    }

    /// <summary>The state of one parse: which exception the lines belong to, and which part of it.</summary>
    private sealed class Run(InAppClassifier classifier, Node root)
    {
        private Node _current = root;
        private Section _section = Section.Message;

        public Node Root { get; } = root;

        public void Process(string line)
        {
            // The last line of an "(Inner Exception #n)" block ends with "<---".
            var closesAggregateInner = line.EndsWith(AggregateInnerEnd, StringComparison.Ordinal);
            if (closesAggregateInner)
            {
                line = line[..^AggregateInnerEnd.Length].TrimEnd();
            }

            ProcessContent(line);

            if (closesAggregateInner)
            {
                while (_current.Kind != NodeKind.AggregateInner && _current.Parent is not null)
                {
                    _current = _current.Parent;
                }

                if (_current.Kind == NodeKind.AggregateInner)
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
                    var node = new Node(type, NodeKind.AggregateInner, _current);
                    _current.AggregateInners.Add(node);
                    Enter(node, message);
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
                if (_current.Kind == NodeKind.Inner)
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
            var node = new Node(type, NodeKind.Inner, _current);
            _current.Inner = node;
            Enter(node, message);
        }

        private void Enter(Node node, string message)
        {
            _current = node;
            _section = Section.Message;
            AddMessage(message);
        }
    }
}
