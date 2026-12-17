using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogLens.AI.Explaining;
using LogLens.Cli.Analysis;
using LogLens.Core.Grouping;
using LogLens.Core.Logs;
using Spectre.Console;

namespace LogLens.Cli.Output;

/// <summary>
/// <c>--json</c>: one JSON document on standard output at the end, nothing else there. The spinner and the model's
/// failure go to standard error, so a script can still see what is happening.
/// </summary>
internal sealed class JsonView(IAnsiConsole stderr, TextWriter stdout) : IReportView
{
    public Task<T> WithStatusAsync<T>(string text, Func<Action<string>, Task<T>> work) => ConsoleView.Status(stderr, text, work);

    public void ShowOverview(Report report)
    {
    }

    public void ShowModelReady(string description)
    {
    }

    public void ShowResult(Report report, MergedGroup group, ExplanationResult result)
    {
    }

    public void ShowModelFailure(Report report) => stderr.MarkupLineInterpolated($"[red]Model unavailable:[/] {report.ModelError}");

    public void ShowDone(Report report)
    {
        stdout.WriteLine(JsonSerializer.Serialize(JsonReport.From(report), Options));
        stdout.Flush();
    }

    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep ← and quotes readable; this is not HTML
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };
}

/// <summary>
/// The <c>--json</c> document. Its shape is a contract: add fields, never rename or remove them without raising
/// <see cref="Version"/>.
/// </summary>
internal sealed record JsonReport(
    int Version,
    IReadOnlyList<JsonFile> Files,
    JsonSummary Summary,
    string? Model,
    string? ModelError,
    IReadOnlyList<JsonGroup> Groups)
{
    public const int CurrentVersion = 1;

    public static JsonReport From(Report report) => new(
        CurrentVersion,
        [.. report.Files.Select(f => new JsonFile(
            f.Source.Name,
            f.Analysis.Format.Name,
            f.Analysis.Grouping.EventCount,
            f.Analysis.Grouping.Groups.Count,
            f.Analysis.Classifier.AppPrefixes,
            f.Analysis.AppPrefixesGuessed))],
        new JsonSummary(
            report.EventCount,
            report.Groups.Count,
            report.Selected.Count,
            report.ExplainedCount,
            report.Cancelled,
            Math.Round(report.Elapsed.TotalSeconds, 1),
            report.ExitCode),
        report.ModelDescription,
        report.ModelError,
        [.. report.Groups.Select(g => JsonGroup.From(report, g))]);
}

internal sealed record JsonFile(string Name, string Format, int Events, int Groups, IReadOnlyList<string> AppPrefixes, bool AppPrefixesGuessed);

internal sealed record JsonSummary(int Events, int Groups, int Selected, int Explained, bool Cancelled, double Seconds, int ExitCode);

/// <param name="Status">
/// <c>not-selected</c> (outside <c>--top</c>/<c>--group</c>, or <c>--no-ai</c>), <c>explained</c>, <c>unreadable</c>
/// (the model's answers could not be read), <c>not-reached</c> (the model failed or Ctrl+C before this group).
/// </param>
internal sealed record JsonGroup(
    int Number,
    string Id,
    FingerprintKind FingerprintKind,
    string Fingerprint,
    LogSeverity? Level,
    int Count,
    int DuplicatesSkipped,
    DateTimeOffset? FirstSeen,
    DateTimeOffset? LastSeen,
    IReadOnlyList<GroupSource> Sources,
    string Problem,
    JsonExceptionInfo? Exception,
    string Message,
    IReadOnlyList<string> Where,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Messages,
    IReadOnlyList<string> Facts,
    IReadOnlyList<string> Hints,
    string Status,
    Explanation? Explanation,
    string? ExplanationError,
    double? ExplanationSeconds)
{
    public static JsonGroup From(Report report, MergedGroup merged)
    {
        var g = merged.Group;
        report.Results.TryGetValue(merged.Number, out var result);
        var status = result is not null ? result.Succeeded ? "explained" : "unreadable"
            : report.Selected.Contains(merged) ? "not-reached"
            : "not-selected";
        var exception = g.Example.Exception is { } e
            ? new JsonExceptionInfo(e.Type, GroupText.FirstLine(e.Message), e.Innermost.Type, GroupText.FirstLine(e.Innermost.Message))
            : null;

        return new JsonGroup(
            merged.Number,
            g.Fingerprint.Id,
            g.Fingerprint.Kind,
            g.Fingerprint.Key,
            g.HighestLevel,
            g.Count,
            g.DuplicatesSkipped,
            g.FirstSeen,
            g.LastSeen,
            merged.Sources,
            GroupText.Problem(g),
            exception,
            g.Example.Message,
            GroupText.Frames(g),
            g.Categories,
            g.Messages,
            g.Facts,
            g.Hints,
            status,
            result?.Explanation,
            result?.Error,
            result is null ? null : Math.Round(result.Duration.TotalSeconds, 1));
    }
}

internal sealed record JsonExceptionInfo(string Type, string Message, string InnermostType, string InnermostMessage);
