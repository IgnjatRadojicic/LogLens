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
        _connectionFailures = _options.ConnectionFailures.ToHashSet(StringComparer.Ordinal);
    }

    private readonly HashSet<string> _connectionFailures;

    public IReadOnlyList<IGroupHandler> Handlers { get; }

    public GroupingResult Group(IEnumerable<LogEvent> events)
    {
        var groups = new Dictionary<string, GroupBuilder>();
        var eventCount = 0;
        var grouped = 0;
        var duplicates = 0;

        // The latest exception waits here until the next one arrives, so that a fuller copy logged right after it
        // can take its place. Only exceptions wait: no other event can land in an exception's group.
        PendingException? pending = null;

        foreach (var logEvent in events)
        {
            var index = eventCount++;
            if (!Fingerprint.IsGroupable(logEvent))
            {
                continue;
            }

            if (logEvent.Exception is null)
            {
                Add(logEvent);
                continue;
            }

            if (pending is not null && pending.IsRepeatedBy(logEvent, index))
            {
                pending.Absorb(logEvent);
                duplicates++;
                continue;
            }

            Flush();
            pending = new PendingException(logEvent, index);
        }

        Flush();

        var result = groups.Values
            .Select(group => group.Build(_options.Hints))
            .OrderByDescending(group => group.HighestLevel)
            .ThenByDescending(group => group.Count)
            .ThenBy(group => group.FirstLine)
            .ToList();
        return new GroupingResult(result, eventCount, grouped, duplicates);

        GroupBuilder Add(LogEvent logEvent)
        {
            var fingerprint = Fingerprint.For(logEvent, Handlers, _connectionFailures);
            if (!groups.TryGetValue(fingerprint.Key, out var group))
            {
                group = new GroupBuilder(fingerprint, logEvent);
                groups.Add(fingerprint.Key, group);
            }

            group.Add(logEvent, Handlers);
            grouped++;
            return group;
        }

        // A duplicate joins the group of the copy that was kept: its own fingerprint can differ (fewer frames, or no
        // exception data for the EF handler), and must not start a group of none.
        void Flush()
        {
            if (pending is null)
            {
                return;
            }

            var group = Add(pending.Kept);
            foreach (var duplicate in pending.Duplicates)
            {
                group.AddDuplicate(duplicate);
            }

            pending = null;
        }
    }

    /// <summary>
    /// Whether two logged exceptions are one failure: the same types and messages all down the chain, and at each
    /// level one copy's frames are the start of the other's. A library that logs before it rethrows (EF Core on a
    /// failed query or save) writes the frames up to itself; the app's later copy has those and the callers above.
    /// </summary>
    internal static bool SameFailure(ExceptionInfo a, ExceptionInfo b) =>
        a.Type == b.Type
        && a.Message == b.Message
        && OneStartsTheOther(a.Frames, b.Frames)
        && (a.Inner is null ? b.Inner is null : b.Inner is not null && SameFailure(a.Inner, b.Inner))
        && a.AggregateInners.Count == b.AggregateInners.Count
        && a.AggregateInners.Zip(b.AggregateInners).All(pair => SameFailure(pair.First, pair.Second));

    private static bool OneStartsTheOther(IReadOnlyList<FrameInfo> a, IReadOnlyList<FrameInfo> b)
    {
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            if (a[i].Method != b[i].Method || a[i].Line != b[i].Line)
            {
                return false;
            }
        }

        return true;
    }

    private static int FrameCount(ExceptionInfo exception) =>
        exception.Frames.Count
        + (exception.Inner is null ? 0 : FrameCount(exception.Inner))
        + exception.AggregateInners.Sum(FrameCount);

    /// <summary>
    /// An exception that has not joined its group yet, with the copies of it logged right after. The copy with the
    /// most frames is kept: it names the app's methods, which the fingerprint and the model need.
    /// </summary>
    private sealed class PendingException(LogEvent first, int index)
    {
        private readonly List<LogEvent> _duplicates = [];
        private LogEvent? _kept;

        public LogEvent Kept => _kept ?? first;

        public IReadOnlyList<LogEvent> Duplicates => _duplicates;

        /// <summary>
        /// The same exception logged again right away by another logger: ASP.NET Core's exception middleware and the
        /// app's own exception handler often both log one unhandled exception, and EF Core logs a failed query before
        /// the app does. A repeat from the same logger is not a duplicate: that is a retry or a second request failing
        /// the same way. Measured from the first copy.
        /// </summary>
        public bool IsRepeatedBy(LogEvent logEvent, int eventIndex) =>
            logEvent.Category != first.Category
            && eventIndex - index <= DuplicateWindowEvents
            && (first.Timestamp is null || logEvent.Timestamp is null || (logEvent.Timestamp.Value - first.Timestamp.Value).Duration() <= DuplicateWindowTime)
            && SameFailure(first.Exception!, logEvent.Exception!);

        /// <summary>Keeps the copy with more frames; on a tie the earlier one, whose data may be fuller.</summary>
        public void Absorb(LogEvent copy)
        {
            if (FrameCount(copy.Exception!) > FrameCount(Kept.Exception!))
            {
                _duplicates.Add(Kept);
                _kept = copy;
            }
            else
            {
                _duplicates.Add(copy);
            }
        }
    }

    /// <summary>The mutable side of an <see cref="ErrorGroup"/> while events are still coming in.</summary>
    private sealed class GroupBuilder(Fingerprint fingerprint, LogEvent example)
    {
        private readonly List<string> _categories = [];
        private readonly List<string> _places = [];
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

            if (logEvent.Exception is { } exception
                && _places.Count < ErrorGroup.MaxPlaces
                && Fingerprint.NearestAppMethod(exception) is { } place
                && !_places.Contains(place))
            {
                _places.Add(place);
            }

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
            _duplicates)
        {
            Places = _places,
        };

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
