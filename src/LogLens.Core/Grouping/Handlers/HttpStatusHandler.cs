using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;
using LogLens.Core.Logs;

namespace LogLens.Core.Grouping.Handlers;

/// <summary>
/// HttpClient's EnsureSuccessStatusCode throws the same HttpRequestException from the same call site for every
/// failed status: "Response status code does not indicate success: 404 (Not Found)." The frames alone would put a
/// 404 and a 500 from one service into one problem, so the status code goes into the fingerprint and becomes a fact.
/// </summary>
public sealed partial class HttpStatusHandler : IGroupHandler
{
    public IEnumerable<string> FingerprintParts(LogEvent logEvent) =>
        Find(logEvent.Exception) is { } status ? [$"http {status.Code}"] : [];

    public IGroupTracker? Track(LogEvent logEvent) =>
        Find(logEvent.Exception) is { } status
            ? new Tracker($"HTTP status {status.Code}{(status.Reason is null ? "" : $" ({status.Reason})")} from a call to another service.")
            : null;

    /// <summary>The status code in the first HttpRequestException of the chain, inner exceptions included.</summary>
    internal static (string Code, string? Reason)? Find(ExceptionInfo? exception)
    {
        if (exception is null)
        {
            return null;
        }

        if (exception.Type.EndsWith("HttpRequestException", StringComparison.Ordinal)
            && StatusRegex().Match(exception.Message) is { Success: true } match)
        {
            return (match.Groups["code"].Value, match.Groups["reason"].Success ? match.Groups["reason"].Value : null);
        }

        return Find(exception.Inner) ?? exception.AggregateInners.Select(Find).FirstOrDefault(found => found is not null);
    }

    private sealed class Tracker(string fact) : IGroupTracker
    {
        public void Observe(LogEvent logEvent)
        {
        }

        public IEnumerable<string> Facts() => [fact];
    }

    [GeneratedRegex(@"status code does not indicate success: (?<code>[1-5]\d{2})(?: \((?<reason>[^)]+)\))?")]
    private static partial Regex StatusRegex();
}
