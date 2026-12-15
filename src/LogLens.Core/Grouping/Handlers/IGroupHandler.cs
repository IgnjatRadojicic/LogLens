using LogLens.Core.Logs;

namespace LogLens.Core.Grouping.Handlers;

/// <summary>
/// Stack-specific knowledge that the generic grouping cannot have: it can sharpen an exception's fingerprint and
/// collect facts about a group (the Postgres error behind EF Core, the jobs behind Hangfire retries).
/// </summary>
public interface IGroupHandler
{
    /// <summary>Extra parts for an exception event's fingerprint; none when the handler has nothing to add.</summary>
    IEnumerable<string> FingerprintParts(LogEvent logEvent);

    /// <summary>
    /// Starts following a group at its first event this handler cares about; the returned tracker has already seen
    /// <paramref name="logEvent"/>. Null when the handler does not care about the event.
    /// </summary>
    IGroupTracker? Track(LogEvent logEvent);
}

/// <summary>Follows one group for one handler.</summary>
public interface IGroupTracker
{
    /// <summary>Called for every later event of the group, in log order.</summary>
    void Observe(LogEvent logEvent);

    /// <summary>One sentence per fact, for the group and the model.</summary>
    IEnumerable<string> Facts();
}
