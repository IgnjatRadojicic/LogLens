using LogLens.Core.Logs;

namespace LogLens.Core.Grouping;

/// <summary>One problem: every event that shares a <see cref="Fingerprint"/>.</summary>
/// <param name="Example">The first event of the group, with its exception and context: what the model is shown.</param>
/// <param name="Count">Events in the group, not counting skipped duplicates.</param>
/// <param name="HighestLevel">The most severe level seen; null when no event had a level (fallback reader).</param>
/// <param name="FirstSeen">Earliest timestamp; null when the format writes none.</param>
/// <param name="LastSeen">Latest timestamp; null when the format writes none.</param>
/// <param name="FirstLine">Line of the first event.</param>
/// <param name="LastLine">Line of the last event.</param>
/// <param name="Categories">Every logger that logged it, in the order first seen.</param>
/// <param name="Messages">Up to 3 messages that differ in more than their values (e.g. a retry and the final give-up).</param>
/// <param name="Facts">What the handlers worked out, e.g. the Postgres error behind a DbUpdateException.</param>
/// <param name="Hints">Advice for the model from <c>loglens.json</c>, by exception type.</param>
/// <param name="DuplicatesSkipped">Events that logged the same exception again right away (another logger, same failure).</param>
public sealed record ErrorGroup(
    Fingerprint Fingerprint,
    LogEvent Example,
    int Count,
    LogSeverity? HighestLevel,
    DateTimeOffset? FirstSeen,
    DateTimeOffset? LastSeen,
    int FirstLine,
    int LastLine,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Facts,
    IReadOnlyList<string> Hints,
    int DuplicatesSkipped)
{
    /// <summary>The most places a group keeps.</summary>
    public const int MaxPlaces = 5;

    /// <summary>
    /// The app's methods nearest to where the exception was thrown, in the order first seen, up to
    /// <see cref="MaxPlaces"/>. More than one when a connection failure was hit from several callers.
    /// </summary>
    public IReadOnlyList<string> Places { get; init; } = [];
}

/// <param name="Groups">Most severe first, then most frequent, then first seen.</param>
/// <param name="EventCount">All events read.</param>
/// <param name="GroupedEventCount">Events counted in a group (skipped duplicates not included).</param>
/// <param name="DuplicatesSkipped">Events skipped as the same exception logged again.</param>
public sealed record GroupingResult(IReadOnlyList<ErrorGroup> Groups, int EventCount, int GroupedEventCount, int DuplicatesSkipped);
