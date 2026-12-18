using System.Collections.Concurrent;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Scheduling;

internal sealed class JobLock
{
    private readonly ConcurrentDictionary<string, string> _owners = new();

    public void Take(string job, string owner)
    {
        if (!_owners.TryAdd(job, owner))
        {
            throw new TimeoutException($"Could not take the lock '{job}' within 5 seconds: held by {_owners[job]}.");
        }
    }
}

internal sealed class Calendar
{
    public TimeZoneInfo Zone(string id) => TimeZoneInfo.FindSystemTimeZoneById(id);

    public DateTime ToUtc(DateTime local, string zone) => TimeZoneInfo.ConvertTimeToUtc(local, TimeZoneInfo.FindSystemTimeZoneById(zone));

    public DateTime SameDayNextYear(DateTime day) => new(day.Year + 1, day.Month, day.Day);

    public DateTime MonthEnd(int year, int month) => new(year, month, 31);

    public TimeSpan Delay(DateTime due, DateTime now) => due - now;

    public void Wait(TimeSpan delay) => Task.Delay(delay).Wait();

    public TimeSpan Interval(string text) => TimeSpan.Parse(text);

    public int MinuteOf(string cron)
    {
        var parts = cron.Split(' ');
        return parts.Length == 5
            ? int.Parse(parts[0])
            : throw new FormatException($"The schedule '{cron}' has {parts.Length} fields; 5 are expected.");
    }
}

internal sealed class JobRunner
{
    private readonly Dictionary<string, Action> _jobs = new() { ["cleanup"] = () => { } };

    public void Run(string name) => _jobs[name]();

    public void RunAll(params Action[] jobs)
    {
        try
        {
            Task.WaitAll([.. jobs.Select(job => Task.Run(job))]);
        }
        catch (AggregateException e)
        {
            throw new InvalidOperationException($"{e.InnerExceptions.Count} of {jobs.Length} jobs failed.", e.InnerExceptions[0]);
        }
    }

    public void StopAfter(TimeSpan limit, CancellationToken stopping)
    {
        using var source = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        source.CancelAfter(limit);
        source.Token.WaitHandle.WaitOne();
        source.Token.ThrowIfCancellationRequested();
    }

    public void Batch(IEnumerable<int> ids, int size) => _ = ids.Chunk(size).Count();

    public int Tree(int depth) => depth > 300 ? throw new InvalidOperationException($"Category tree deeper than 300 levels at category {depth % 2 + 71}.") : Tree(depth + 1);
}

internal sealed class Worker : IDisposable
{
    private readonly SemaphoreSlim _slots = new(1, 1);

    public void Enter() => _slots.Wait(0);

    public void Leave() => _slots.Release();

    public void Dispose() => _slots.Dispose();
}

internal static class SchedulingEndpoints
{
    private const string Jobs = "Shop.Scheduling.JobRunner";

    public static IEnumerable<Problem> Map()
    {
        var calendar = new Calendar();
        var runner = new JobRunner();
        return
        [
            new("job-unknown-name", Medium, Crash, true, "The schedule names a job 'clean-up', but the registered job is called 'cleanup'.",
                log =>
                {
                    log.Info(Jobs, "Run {RunId}: registered jobs are {Jobs}", 5001, "cleanup");
                    log.Handle(Jobs, "Run {RunId} failed", () => runner.Run("clean-up"), 5001);
                }),
            new("job-lock-held", Medium, Crash, true, "Another server (worker-2) still holds the lock of the same job, so this run could not start.",
                log =>
                {
                    var locks = new JobLock();
                    locks.Take("monthly-report", "worker-2");
                    log.Handle(Jobs, "Run {RunId} of monthly-report failed", () => locks.Take("monthly-report", "worker-1"), 5002);
                }),
            new("job-time-zone-id", Medium, Crash, true, "The time zone id 'Europe/Belgrad' is misspelled; it should be Europe/Belgrade.",
                log => log.Handle(Jobs, "Planning run {RunId} failed", () => calendar.Zone("Europe/Belgrad"), 5003)),
            new("job-dst-gap", Hard, Crash, true, "The job is planned for 02:30 on 29 March 2026, a time that does not exist in that zone because the clocks jump from 02:00 to 03:00.",
                log => log.Handle(Jobs, "Planning run {RunId} for {Local} {Zone} failed",
                    () => calendar.ToUtc(new(2026, 3, 29, 2, 30, 0), "Europe/Berlin"), 5004, "2026-03-29 02:30", "Europe/Berlin")),
            new("job-leap-day", Hard, Crash, true, "The subscription started on 29 February 2028, and SameDayNextYear builds 29 February 2029, which does not exist.",
                log => log.Handle(Jobs, "Renewal {RunId} of the subscription from {Start} failed", () => calendar.SameDayNextYear(new(2028, 2, 29)), 5005, "2028-02-29")),
            new("job-month-end", Medium, Crash, true, "MonthEnd always uses day 31, and November has only 30 days.",
                log => log.Handle(Jobs, "Month-end run {RunId} for {Month} failed", () => calendar.MonthEnd(2026, 11), 5006, "2026-11")),
            new("job-negative-delay", Hard, Crash, true, "The due time (06:00) was already past when the app started at 09:15, so the computed delay is negative, which Task.Delay refuses.",
                log =>
                {
                    log.Info(Jobs, "Run {RunId} is due at {Due}, now it is {Now}", 5007, "06:00", "09:15");
                    log.Handle(Jobs, "Waiting for run {RunId} failed", () => calendar.Wait(calendar.Delay(new(2026, 12, 18, 6, 0, 0), new(2026, 12, 18, 9, 15, 0))), 5007);
                }),
            new("job-interval-format", Easy, Crash, true, "The interval is configured as '15m', and TimeSpan.Parse does not understand that form; 00:15:00 would work.",
                log => log.Handle(Jobs, "Planning run {RunId} failed", () => calendar.Interval("15m"), 5008)),
            new("job-interval-days", Hard, Crash, true, "The interval '36:00' was meant as 36 hours, but TimeSpan allows hours only up to 23; 36 hours are written 1.12:00.",
                log => log.Handle(Jobs, "Planning run {RunId} failed", () => calendar.Interval("36:00"), 5009)),
            new("job-cron-seconds", Easy, Crash, true, "The schedule has 6 fields, with seconds in front, and the scheduler expects 5.",
                log => log.Handle(Jobs, "Planning run {RunId} failed", () => calendar.MinuteOf("0 15 3 * * *"), 5010)),
            new("job-one-of-many", Medium, Crash, true, "One of three parallel jobs failed because the folder it exports to is read-only.",
                log => log.Handle(Jobs, "Nightly run {RunId} failed",
                    () => runner.RunAll(() => { }, ExportCustomers, () => { }), 5011)),
            new("job-time-limit", Medium, Crash, true, "The job did not finish within its limit of 1 second, so its token was cancelled.",
                log =>
                {
                    log.Info(Jobs, "Run {RunId} started with a limit of {Seconds} s", 5012, 1);
                    log.Handle(Jobs, "Run {RunId} failed after {Seconds} s", () => runner.StopAfter(TimeSpan.FromSeconds(1), CancellationToken.None), 5012, 1);
                }),
            new("job-shutdown", Medium, Expected, true, "The app was shutting down for a deployment, which cancelled the running job on purpose.",
                log =>
                {
                    log.Info(Jobs, "Application is shutting down, cancelling run {RunId}", 5013);
                    log.Optional(Jobs, "Run {RunId} cancelled", () => runner.StopAfter(TimeSpan.FromMinutes(1), new CancellationToken(canceled: true)), 5013);
                }),
            new("job-batch-size-zero", Medium, Crash, true, "The batch size is 0, because the setting Jobs:BatchSize is missing, and Chunk needs at least 1.",
                log =>
                {
                    log.Info(Jobs, "Run {RunId}: Jobs:BatchSize is not set, using {Size}", 5014, 0);
                    log.Handle(Jobs, "Run {RunId} failed", () => runner.Batch([1, 2, 3], 0), 5014);
                }),
            new("job-category-loop", Hard, Crash, false, "Category 71 has category 72 as its parent and the other way round, so walking up the tree never ends.",
                log => log.Handle(Jobs, "Building the category tree in run {RunId} failed", () => runner.Tree(290), 5015)),
            new("job-release-twice", Hard, Crash, true, "Leave is called without a matching Enter, so the semaphore is released more often than it was taken.",
                log =>
                {
                    using var worker = new Worker();
                    worker.Enter();
                    worker.Leave();
                    log.Handle(Jobs, "Run {RunId} failed while finishing", worker.Leave, 5016);
                }),
            new("job-disposed-worker", Medium, Crash, true, "The run uses a worker that was already disposed, because the previous run disposed the shared instance when it ended.",
                log =>
                {
                    var worker = new Worker();
                    worker.Dispose();
                    log.Info(Jobs, "Previous run ended and disposed the shared worker, next is run {RunId}", 5017);
                    log.Handle(Jobs, "Run {RunId} failed while starting", worker.Enter, 5017);
                }),
            new("job-overlap-skipped", Easy, Expected, true, "The previous run was still going, and the scheduler skips a run instead of starting a second one, as designed.",
                log => log.Warn(Jobs, null, "Run {RunId} skipped: the previous run is still in progress and overlapping runs are turned off", 5018)),
            new("job-late-start", Hard, Handled, true, "All 4 worker slots were taken by image exports, so the run had to wait 26 minutes for a free one.",
                log =>
                {
                    log.Info(Jobs, "Run {RunId} waits for a worker slot: {Used} of {Total} used by image-export", 5019, 4, 4);
                    log.Warn(Jobs, null, "Run {RunId} started {Minutes} minutes late", 5019, 26);
                }),
            new("job-retry-succeeded", Medium, Handled, true, "The first attempt failed because the report service returned 503; the retry worked, so nothing is lost.",
                log =>
                {
                    log.Info(Jobs, "Run {RunId}: attempt {Attempt} got {Status} from reports.internal", 5020, 1, 503);
                    log.Warn(Jobs, null, "Run {RunId} succeeded on attempt {Attempt}", 5020, 2);
                }),
        ];
    }

    private static void ExportCustomers() =>
        throw new UnauthorizedAccessException("Access to the path '/mnt/exports/customers.csv' is denied: the file system is read-only.");
}
