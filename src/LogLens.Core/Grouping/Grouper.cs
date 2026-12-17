using System.Text;
using LogLens.Core.Configuration;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping.Handlers;
using LogLens.Core.Logs;

namespace LogLens.Core.Grouping;

/// <summary>
/// Turns the stream of events into problems. It loops over the events once and keeps one small builder per
/// fingerprint, so memory grows with the number of distinct problems, not with the size of the log.
/// </summary>
public sealed class Grouper
{
    /// <summary>A repeat of the same exception counts as a duplicate only within this many events...</summary>
    public const int DuplicateWindowEvents = 3;

    /// <summary>...and within this time, when the events have timestamps.</summary>
    public static readonly TimeSpan DuplicateWindowTime = TimeSpan.FromSeconds(2);

    /// <summary>How many different messages a group keeps.</summary>
    public const int MessageVariants = 3;

    private readonly LogLensOptions _options;

    public Grouper(LogLensOptions? options = null)
    {
        _options = options ?? LogLensOptions.Default;
        Handlers = [new EfNpgsqlHandler(_options.SqlStates), new HttpStatusHandler(), new HangfireHandler()];
    }

    public IReadOnlyList<IGroupHandler> Handlers { get; }

    public GroupingResult Group(IEnumerable<LogEvent> events)
    {
        var groups = new Dictionary<string, GroupBuilder>();
        var eventCount = 0;
        var grouped = 0;
        var duplicates = 0;
        LastException? last = null;

        foreach (var logEvent in events)
        {
            var index = eventCount++;
            if (!Fingerprint.IsGroupable(logEvent))
            {
                continue;
            }

            // A duplicate joins the group of the event it repeats: its own fingerprint can differ (the EF handler
            // reads the exception's data, which one logger may leave out), and must not start a group of none.
            var signature = logEvent.Exception is { } exception ? Signature(exception) : null;
            if (signature is not null && last is not null && IsDuplicate(last, logEvent, signature, index))
            {
                groups[last.GroupKey].AddDuplicate(logEvent);
                duplicates++;
                continue;
            }

            var fingerprint = Fingerprint.For(logEvent, Handlers);
            if (!groups.TryGetValue(fingerprint.Key, out var group))
            {
                group = new GroupBuilder(fingerprint, logEvent);
                groups.Add(fingerprint.Key, group);
            }

            if (signature is not null)
            {
                last = new LastException(signature, logEvent.Category, logEvent.Timestamp, index, fingerprint.Key);
            }

            group.Add(logEvent, Handlers);
            grouped++;
        }

        var result = groups.Values
            .Select(group => group.Build(_options.Hints))
            .OrderByDescending(group => group.HighestLevel)
            .ThenByDescending(group => group.Count)
            .ThenBy(group => group.FirstLine)
            .ToList();
        return new GroupingResult(result, eventCount, grouped, duplicates);
    }

    /// <summary>
    /// The same exception logged again right away by another logger: ASP.NET Core's exception middleware and the
    /// app's own exception handler often both log one unhandled exception. A repeat from the same logger is not a
    /// duplicate: that is a retry or a second request failing the same way.
    /// </summary>
    private static bool IsDuplicate(LastException last, LogEvent logEvent, string signature, int index) =>
        last.Signature == signature
        && last.Category != logEvent.Category
        && index - last.Index <= DuplicateWindowEvents
        && (last.Timestamp is null || logEvent.Timestamp is null || (logEvent.Timestamp.Value - last.Timestamp.Value).Duration() <= DuplicateWindowTime);

    /// <summary>Everything that makes two logged exceptions the same one: types, messages, frames with their lines.</summary>
    internal static string Signature(ExceptionInfo exception)
    {
        var text = new StringBuilder();
        Append(exception);
        return text.ToString();

        void Append(ExceptionInfo current)
        {
            text.Append(current.Type).Append('\n').Append(current.Message).Append('\n');
            foreach (var frame in current.Frames)
            {
                text.Append(frame.Method).Append(':').Append(frame.Line).Append('\n');
            }

            if (current.Inner is not null)
            {
                text.Append("--->\n");
                Append(current.Inner);
            }

            foreach (var inner in current.AggregateInners)
            {
                text.Append("--->\n");
                Append(inner);
            }
        }
    }

    private sealed record LastException(string Signature, string? Category, DateTimeOffset? Timestamp, int Index, string GroupKey);

    /// <summary>The mutable side of an <see cref="ErrorGroup"/> while events are still coming in.</summary>
    private sealed class GroupBuilder(Fingerprint fingerprint, LogEvent example)
    {
        private readonly List<string> _categories = [];
        private readonly Dictionary<string, string> _messages = [];
        private readonly Dictionary<IGroupHandler, IGroupTracker> _trackers = [];
        private int _count;
        private int _duplicates;
        private LogSeverity? _highestLevel;
        private DateTimeOffset? _firstSeen;
        private DateTimeOffset? _lastSeen;
        private int _lastLine;

        public void Add(LogEvent logEvent, IReadOnlyList<IGroupHandler> handlers)
        {
            _count++;
            _lastLine = logEvent.LineNumber;
            if (logEvent.Level > _highestLevel || _highestLevel is null)
            {
                _highestLevel = logEvent.Level ?? _highestLevel;
            }

            if (logEvent.Timestamp is { } timestamp)
            {
                _firstSeen = _firstSeen is null || timestamp < _firstSeen ? timestamp : _firstSeen;
                _lastSeen = _lastSeen is null || timestamp > _lastSeen ? timestamp : _lastSeen;
            }

            AddCategory(logEvent);

            if (logEvent.Message.Length > 0 && _messages.Count < MessageVariants)
            {
                _messages.TryAdd(MessageNormalizer.Normalize(logEvent.Message), logEvent.Message);
            }

            foreach (var handler in handlers)
            {
                if (_trackers.TryGetValue(handler, out var tracker))
                {
                    tracker.Observe(logEvent);
                }
                else if (handler.Track(logEvent) is { } started)
                {
                    _trackers.Add(handler, started);
                }
            }
        }

        public void AddDuplicate(LogEvent logEvent)
        {
            _duplicates++;
            AddCategory(logEvent);
        }

        public ErrorGroup Build(IReadOnlyDictionary<string, string> hints) => new(
            fingerprint,
            example,
            _count,
            _highestLevel,
            _firstSeen,
            _lastSeen,
            example.LineNumber,
            _lastLine,
            _categories,
            [.. _messages.Values],
            [.. _trackers.Values.SelectMany(tracker => tracker.Facts())],
            [.. ExceptionTypes(example.Exception).Distinct().Where(hints.ContainsKey).Select(type => $"{type}: {hints[type]}")],
            _duplicates);

        private void AddCategory(LogEvent logEvent)
        {
            if (logEvent.Category is { } category && !_categories.Contains(category))
            {
                _categories.Add(category);
            }
        }

        private static IEnumerable<string> ExceptionTypes(ExceptionInfo? exception)
        {
            if (exception is null)
            {
                yield break;
            }

            yield return exception.Type;
            foreach (var inner in ExceptionTypes(exception.Inner).Concat(exception.AggregateInners.SelectMany(ExceptionTypes)))
            {
                yield return inner;
            }
        }
    }
}
