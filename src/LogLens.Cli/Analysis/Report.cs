using LogLens.AI.Explaining;
using LogLens.Core.Grouping;

namespace LogLens.Cli.Analysis;

/// <summary>Everything one <c>loglens analyze</c> run found and explained, for the console and the JSON output.</summary>
internal sealed class Report
{
    public required IReadOnlyList<FileAnalysis> Files { get; init; }

    /// <summary>Every problem, merged across the logs, in table order.</summary>
    public required IReadOnlyList<MergedGroup> Groups { get; init; }

    /// <summary>The groups chosen for explaining (<c>--top</c>, <c>--group</c>); empty with <c>--no-ai</c>.</summary>
    public required IReadOnlyList<MergedGroup> Selected { get; init; }

    /// <summary>Outcomes by group number, for the selected groups the model got to.</summary>
    public Dictionary<int, ExplanationResult> Results { get; } = [];

    /// <summary>Which model answered; null when none was started.</summary>
    public string? ModelDescription { get; set; }

    /// <summary>Why the model could not start or stopped answering; null when it did not fail.</summary>
    public string? ModelError { get; set; }

    /// <summary>True when Ctrl+C stopped the run.</summary>
    public bool Cancelled { get; set; }

    /// <summary>
    /// True when Ctrl+C came while the model was writing an answer. Foundry Local does not notice that the request
    /// was dropped: it finishes the answer, then frees the model's memory (about 50 s on this laptop), because it
    /// refuses to unload a model that is still answering.
    /// </summary>
    public bool StoppedMidAnswer { get; set; }

    public TimeSpan Elapsed { get; set; }

    public int EventCount => Files.Sum(f => f.Analysis.Grouping.EventCount);

    public int ExplainedCount => Results.Values.Count(r => r.Succeeded);

    /// <summary>The selected groups that got no explanation: unreadable answers, model failure or Ctrl+C.</summary>
    public IEnumerable<MergedGroup> Unexplained => Selected.Where(g => !(Results.TryGetValue(g.Number, out var r) && r.Succeeded));

    /// <summary>2 when the model failed or the run was stopped, else 1 when problems were found, else 0.</summary>
    public int ExitCode => ModelError is not null || Cancelled ? ExitCodes.Failure : Groups.Count > 0 ? ExitCodes.ProblemsFound : ExitCodes.Clean;
}

internal static class ExitCodes
{
    /// <summary>The logs have no problems.</summary>
    public const int Clean = 0;

    /// <summary>Problems were found (and explained, as far as asked).</summary>
    public const int ProblemsFound = 1;

    /// <summary>Bad arguments, an unreadable file, the model failed, or Ctrl+C.</summary>
    public const int Failure = 2;
}
