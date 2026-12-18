using System.Diagnostics;
using LogLens.AI.Explaining;
using LogLens.AI.Foundry;
using LogLens.Core.Grouping;
using LogLens.Core;

namespace LogLens.Cli.Analysis;

/// <param name="Sources">The logs, in the order given.</param>
/// <param name="FormatName"><c>--format</c>; null to detect each log's format.</param>
/// <param name="ConfigPath"><c>--config</c>; null to look for loglens.json.</param>
/// <param name="UseModel">False with <c>--no-ai</c>.</param>
/// <param name="Top">How many groups to explain, from the top of the table; 0 for all.</param>
/// <param name="GroupSelector"><c>--group</c>: a number from the table or the start of a group id; explains only that group.</param>
internal sealed record AnalyzeRequest(
    IReadOnlyList<LogSource> Sources,
    string? FormatName,
    string? ConfigPath,
    bool UseModel,
    int Top,
    string? GroupSelector,
    bool DoubleCheck = false);

/// <summary>What the runner shows while it works: the console view or the JSON view.</summary>
internal interface IReportView
{
    /// <summary>Runs <paramref name="work"/> under a spinner; <c>update</c> changes its text.</summary>
    Task<T> WithStatusAsync<T>(string text, Func<Action<string>, Task<T>> work);

    /// <summary>The logs are read and grouped: the overview.</summary>
    void ShowOverview(Report report);

    void ShowModelReady(string description);

    /// <summary>One selected group is done: explained, or its answers could not be read.</summary>
    void ShowResult(Report report, MergedGroup group, ExplanationResult result);

    /// <summary>The model could not start or stopped answering.</summary>
    void ShowModelFailure(Report report);

    /// <summary>The end: the summary line, or the JSON document.</summary>
    void ShowDone(Report report);
}

/// <summary>
/// <c>loglens analyze</c> without the console: read and group every log, merge the groups, show the overview, then
/// start the model and explain the selected groups one by one. The model starts only when there is something to explain.
/// </summary>
internal sealed class AnalyzeRunner(IModelHost modelHost, IReportView view, TextReader stdin)
{
    public async Task<Report> RunAsync(AnalyzeRequest request, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        var options = LogSource.LoadOptions(request.ConfigPath, request.Sources);
        var analyzer = new LogAnalyzer(options);

        var files = await view.WithStatusAsync("Reading the logs", update => Task.Run(() =>
        {
            var analyses = new List<FileAnalysis>();
            foreach (var source in request.Sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                update($"Reading {source.Name}");
                analyses.Add(new FileAnalysis(source, AnalyzeOne(analyzer, source, request.FormatName)));
            }

            return analyses;
        }, cancellationToken));

        var groups = GroupMerger.Merge([.. files.Select(f => (f.Source.Name, f.Analysis))]);
        var report = new Report
        {
            Files = files,
            Groups = groups,
            Selected = Select(groups, request) is var selected && request.UseModel ? selected : [], // a bad --group fails even with --no-ai
        };
        view.ShowOverview(report);

        if (report.Selected.Count > 0)
        {
            await ExplainAsync(report, request.DoubleCheck, cancellationToken);
        }

        report.Elapsed = clock.Elapsed;
        view.ShowDone(report);
        return report;
    }

    private LogAnalysis AnalyzeOne(LogAnalyzer analyzer, LogSource source, string? formatName)
    {
        try
        {
            return source.Analyze(analyzer, formatName, stdin);
        }
        catch (ArgumentException e) when (formatName is not null)
        {
            throw new CliException(e.Message); // unknown --format: the message lists the known ones
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"Could not read {source.Name}: {e.Message}");
        }
    }

    internal static IReadOnlyList<MergedGroup> Select(IReadOnlyList<MergedGroup> groups, AnalyzeRequest request)
    {
        if (request.GroupSelector is not { } selector)
        {
            return request.Top > 0 ? [.. groups.Take(request.Top)] : groups;
        }

        var match = int.TryParse(selector, out var number)
            ? groups.FirstOrDefault(g => g.Number == number)
            : groups.FirstOrDefault(g => g.Group.Fingerprint.Id.StartsWith(selector, StringComparison.OrdinalIgnoreCase));
        return match is null
            ? throw new CliException($"There is no group '{selector}': use a number from the table (1 to {groups.Count}) or a group id.")
            : [match];
    }

    private async Task ExplainAsync(Report report, bool doubleCheck, CancellationToken cancellationToken)
    {
        IModelSession session;
        try
        {
            session = await view.WithStatusAsync("Starting the model", async update =>
            {
                using var status = new StoppingStatus(update, cancellationToken);
                return await modelHost.StartAsync(new StatusProgress(status.Update), cancellationToken);
            });
        }
        catch (ModelUnavailableException e)
        {
            report.ModelError = e.Message;
            view.ShowModelFailure(report);
            return;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            report.Cancelled = true;
            return;
        }

        await using (session)
        {
            report.ModelDescription = session.Description;
            view.ShowModelReady(session.Description);
            var explainer = new ProblemExplainer(session.ChatClient);

            for (var i = 0; i < report.Selected.Count; i++)
            {
                var group = report.Selected[i];
                ExplanationResult result;
                try
                {
                    var text = $"Explaining group {group.Number} ({i + 1} of {report.Selected.Count})";
                    result = await view.WithStatusAsync(text, _ => explainer.ExplainAsync(group.Group, cancellationToken));
                    if (doubleCheck && result.Explanation is { } explanation)
                    {
                        var evidence = await view.WithStatusAsync(
                            $"Double-checking group {group.Number}", _ => explainer.DoubleCheckAsync(group.Group, explanation, cancellationToken));
                        result = result with { Explanation = explanation with { Evidence = evidence } };
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    report.Cancelled = true;
                    report.StoppedMidAnswer = true;
                    return;
                }
                catch (Exception e)
                {
                    // The model stopped answering (host crash, timeout): every later group would fail the same way.
                    report.ModelError = $"The model stopped answering at group {group.Number}: {e.Message}";
                    view.ShowModelFailure(report);
                    return;
                }

                report.Results[group.Number] = result;
                view.ShowResult(report, group, result);
            }
        }
    }

    /// <summary>
    /// Reports progress straight away, on the caller's thread: <see cref="Progress{T}"/> would post to the thread pool,
    /// and a late update could overwrite the next status.
    /// </summary>
    internal sealed class StatusProgress(Action<string> update) : IProgress<BackendProgress>
    {
        public void Report(BackendProgress value) =>
            update(value.Percent is { } percent ? $"{value.Step} {percent:0}%" : value.Step);
    }
}
