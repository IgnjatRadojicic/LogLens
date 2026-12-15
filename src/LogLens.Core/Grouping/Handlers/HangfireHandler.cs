using System.Text.RegularExpressions;
using LogLens.Core.Logs;

namespace LogLens.Core.Grouping.Handlers;

/// <summary>
/// Hangfire's automatic retries log the same failure again on every attempt:
/// <code>
/// Failed to process the job '42': an exception occurred. Retry attempt 1 of 3 will be performed in 00:00:31.
/// Failed to process the job '42': an exception occurred. Job was automatically deleted because the retry attempt count exceeded 3.
/// </code>
/// The exception is the same, so grouping already puts them together; this handler counts what a reader wants to
/// know: how many jobs failed and how many gave up after their last retry. A "Failed to process the job" message
/// without "Retry attempt" is a give-up (deleted or moved to the Failed state).
/// </summary>
public sealed partial class HangfireHandler : IGroupHandler
{
    /// <summary>How many job ids a fact lists before it only counts them.</summary>
    public const int ListedJobs = 5;

    public IEnumerable<string> FingerprintParts(LogEvent logEvent) => [];

    public IGroupTracker? Track(LogEvent logEvent)
    {
        if (!JobRegex().IsMatch(logEvent.Message))
        {
            return null;
        }

        var tracker = new Tracker();
        tracker.Observe(logEvent);
        return tracker;
    }

    private sealed class Tracker : IGroupTracker
    {
        private readonly List<string> _jobs = [];
        private readonly List<string> _gaveUp = [];
        private int _attempts;

        public void Observe(LogEvent logEvent)
        {
            var match = JobRegex().Match(logEvent.Message);
            if (!match.Success)
            {
                return;
            }

            var job = match.Groups["job"].Value;
            _attempts++;
            if (!_jobs.Contains(job))
            {
                _jobs.Add(job);
            }

            if (!logEvent.Message.Contains("Retry attempt", StringComparison.Ordinal) && !_gaveUp.Contains(job))
            {
                _gaveUp.Add(job);
            }
        }

        public IEnumerable<string> Facts()
        {
            var fact = $"Hangfire: {_attempts} failed attempts across {Count(_jobs.Count, "job")} ({List(_jobs)}); ";
            fact += _gaveUp.Count == 0
                ? "none has given up yet, all are still being retried."
                : $"{Count(_gaveUp.Count, "job")} gave up after the last retry ({List(_gaveUp)}).";
            return [fact];
        }

        private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

        private static string List(List<string> jobs) =>
            string.Join(", ", jobs.Take(ListedJobs)) + (jobs.Count > ListedJobs ? $" and {jobs.Count - ListedJobs} more" : "");
    }

    [GeneratedRegex(@"Failed to process the job '(?<job>[^']+)'")]
    private static partial Regex JobRegex();
}
