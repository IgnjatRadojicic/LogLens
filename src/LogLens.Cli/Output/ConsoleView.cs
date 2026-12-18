using System.Globalization;
using LogLens.AI.Explaining;
using LogLens.Cli.Analysis;
using LogLens.Core.Grouping;
using LogLens.Core.Logs;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace LogLens.Cli.Output;

/// <summary>The human report: overview table, one panel per explained group, a summary line.</summary>
internal sealed class ConsoleView(IAnsiConsole console) : IReportView
{
    private const int ProblemWidth = 90;

    public Task<T> WithStatusAsync<T>(string text, Func<Action<string>, Task<T>> work) => Status(console, text, work);

    /// <summary>A spinner on <paramref name="console"/>; also used by the JSON view, on standard error.</summary>
    public static Task<T> Status<T>(IAnsiConsole console, string text, Func<Action<string>, Task<T>> work) =>
        console.Status()
            .Spinner(Spinner.Known.Dots)
            .StartAsync(Markup.Escape(text), context => work(status => context.Status(Markup.Escape(status))));

    public void ShowOverview(Report report)
    {
        foreach (var file in report.Files)
        {
            var analysis = file.Analysis;
            console.MarkupLineInterpolated(
                $"[bold]{file.Source.Name}[/] [grey]·[/] {analysis.Format.Name} [grey]·[/] {analysis.Grouping.EventCount:N0} events [grey]·[/] {analysis.Grouping.Groups.Count} groups");
            if (analysis.AppPrefixesGuessed)
            {
                console.MarkupLineInterpolated(
                    $"[grey]  App code guessed as {string.Join(", ", analysis.Classifier.AppPrefixes)} (set appPrefixes in loglens.json if that is wrong)[/]");
            }
        }

        console.WriteLine();
        if (report.Groups.Count == 0)
        {
            console.MarkupLine("[green]No problems found.[/]");
            return;
        }

        console.Write(OverviewTable(report));
        console.WriteLine();
    }

    public void ShowModelReady(string description) => console.MarkupLineInterpolated($"[grey]Model: {description}[/]");

    public void ShowResult(Report report, MergedGroup group, ExplanationResult result)
    {
        console.Write(result.Succeeded
            ? ExplanationPanel(group, result.Explanation)
            : FactsPanel(group, $"The model's answers could not be read: {result.Error}"));
        console.WriteLine();
    }

    public void ShowModelFailure(Report report)
    {
        console.Write(new Panel(new Markup(
                $"{Markup.Escape(report.ModelError ?? "")}\n\n[grey]Run[/] loglens doctor [grey]to check Foundry Local.[/]"))
            .Header(" Model unavailable ")
            .BorderColor(Color.Red));
        console.WriteLine();

        foreach (var group in report.Selected.Where(g => !report.Results.ContainsKey(g.Number)))
        {
            console.Write(FactsPanel(group, "Not explained: the model was not available."));
            console.WriteLine();
        }
    }

    public void ShowDone(Report report) => console.MarkupLine(SummaryMarkup(report));

    internal static Table OverviewTable(Report report)
    {
        var several = report.Files.Count > 1;
        var table = new Table().Border(TableBorder.Rounded).BorderColor(Color.Grey);
        table.AddColumn(new TableColumn("#").RightAligned());
        table.AddColumn(new TableColumn("Level").NoWrap());
        table.AddColumn(new TableColumn("Count").RightAligned().NoWrap());
        table.AddColumn(new TableColumn("Last seen").NoWrap());
        table.AddColumn("Problem");
        table.AddColumn("Where");
        if (several)
        {
            table.AddColumn(new TableColumn("Files").RightAligned());
        }

        foreach (var group in report.Groups)
        {
            var g = group.Group;
            var color = LevelColor(g.HighestLevel);
            List<IRenderable> cells =
            [
                new Text(group.Number.ToString(CultureInfo.InvariantCulture)),
                new Text(g.HighestLevel?.ToString() ?? "-", new Style(color)),
                new Text(g.Count.ToString("N0", CultureInfo.InvariantCulture)),
                new Text(g.LastSeen?.ToString("MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? "-"),
                new Text(GroupText.Cut(GroupText.Problem(g), ProblemWidth)),
                new Text(GroupText.Where(g), new Style(Color.Grey)),
            ];
            if (several)
            {
                cells.Add(new Text(group.Sources.Count.ToString(CultureInfo.InvariantCulture)));
            }

            table.AddRow(cells);
        }

        return table;
    }

    internal static Panel ExplanationPanel(MergedGroup group, Explanation explanation)
    {
        var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
        Row(grid, "What happened", explanation.WhatHappened);
        Row(grid, GroupText.CauseHeading(explanation), explanation.LikelyCause);
        Row(grid, "Suggested fix", explanation.SuggestedFix);
        if (GroupText.Frames(group.Group) is { Count: > 0 } frames)
        {
            Row(grid, "Where", string.Join(" ← ", frames.Select(GroupText.ShortMethod)));
        }

        if (explanation.Evidence is { } evidence)
        {
            Row(grid, "Evidence", $"{Lower(evidence.Level)}: {evidence.Reason}{(evidence.DoubleChecked ? " (double-checked)" : "")}");
            if (explanation.EvidenceQuote.Length > 0)
            {
                Row(grid, "Quote", explanation.EvidenceQuote);
            }

            if (evidence.AlternativeCause is { } alternative)
            {
                Row(grid, "Samples say", alternative);
            }
        }

        var meta = string.Join(" · ",
            KindText(explanation.Kind),
            explanation.Category,
            $"severity {Lower(explanation.Severity)}",
            Seen(group));
        var body = new Rows(grid, new Text(""), new Text(meta, new Style(Color.Grey)));

        return new Panel(body)
            .Header($" #{group.Number}  {Markup.Escape(explanation.Title)} ")
            .BorderColor(SeverityColor(explanation.Severity))
            .Expand();
    }

    /// <summary>What LogLens itself knows about a group, for groups the model did not explain.</summary>
    internal static Panel FactsPanel(MergedGroup group, string reason)
    {
        var g = group.Group;
        var grid = new Grid().AddColumn(new GridColumn().NoWrap()).AddColumn();
        Row(grid, "Problem", GroupText.Problem(g));
        if (GroupText.Frames(g) is { Count: > 0 } frames)
        {
            Row(grid, "Where", string.Join(" ← ", frames.Select(GroupText.ShortMethod)));
        }

        foreach (var fact in g.Facts)
        {
            Row(grid, "Fact", fact);
        }

        foreach (var message in g.Messages)
        {
            Row(grid, "Logged", GroupText.Cut(GroupText.FirstLine(message), 200));
        }

        var body = new Rows(grid, new Text(""), new Text($"{Seen(group)} · {reason}", new Style(Color.Grey)));
        var title = g.Example.Exception is { } exception ? GroupText.ShortType(exception.Type) : g.HighestLevel?.ToString() ?? "Problem";
        return new Panel(body)
            .Header($" #{group.Number}  {Markup.Escape(title)} ")
            .BorderColor(LevelColor(g.HighestLevel))
            .Expand();
    }

    internal static string SummaryMarkup(Report report)
    {
        var elapsed = Duration(report.Elapsed);
        if (report.Groups.Count == 0)
        {
            return $"[grey]Read {report.EventCount:N0} events in {elapsed}.[/]";
        }

        if (report.Selected.Count == 0)
        {
            return $"Found {report.Groups.Count} problem groups in {report.EventCount:N0} events in {elapsed}. [grey]Run without --no-ai to explain them.[/]";
        }

        var done = $"{report.ExplainedCount} of {report.Selected.Count} explained";
        var line = report.Cancelled ? $"[yellow]Stopped by Ctrl+C:[/] {done}."
            : report.ModelError is not null ? $"[red]Done:[/] {done}: the model was not available."
            : $"[green]Done:[/] {done} in {elapsed}.";

        var left = report.Groups.Count - report.Selected.Count;
        if (left > 0 && report.Selected.Count > 1)
        {
            line += $" [grey]{left} more not explained: --top 0 explains all, --group <n> one of them.[/]";
        }

        if (report.StoppedMidAnswer)
        {
            line += $"{Environment.NewLine}[grey]{StoppedMidAnswerNote}[/]";
        }

        return line;
    }

    /// <summary>Shown under the summary when Ctrl+C came while the model was answering.</summary>
    internal const string StoppedMidAnswerNote =
        "Foundry Local finishes the answer it was writing, then frees the model's memory, within about a minute.";

    private static void Row(Grid grid, string label, string text) =>
        grid.AddRow(new Text(label, new Style(Color.Grey, decoration: Decoration.Bold)), new Text(text));

    private static string Seen(MergedGroup group)
    {
        var count = group.Group.Count == 1 ? "seen once" : $"seen {group.Group.Count:N0} times";
        var where = group.Sources is [var only]
            ? only.FirstLine == only.LastLine ? $"line {only.FirstLine}" : $"lines {only.FirstLine}–{only.LastLine}"
            : $"in {group.Sources.Count} logs";
        return $"{count} · {where} · id {group.Group.Fingerprint.Id}";
    }

    private static string KindText(ProblemKind kind) => kind switch
    {
        ProblemKind.Crash => "crash",
        ProblemKind.HandledFailure => "handled failure",
        ProblemKind.Expected => "expected",
        _ => "kind unknown",
    };

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();

    internal static Color SeverityColor(ProblemSeverity severity) => severity switch
    {
        ProblemSeverity.Critical => Color.Red,
        ProblemSeverity.High => Color.DarkOrange,
        ProblemSeverity.Medium => Color.Yellow,
        ProblemSeverity.Low => Color.Green,
        _ => Color.Grey,
    };

    internal static Color LevelColor(LogSeverity? level) => level switch
    {
        >= LogSeverity.Error => Color.Red,
        LogSeverity.Warning => Color.Yellow,
        _ => Color.Grey,
    };

    internal static string Duration(TimeSpan elapsed) => elapsed.TotalMinutes >= 1
        ? $"{(int)elapsed.TotalMinutes}:{elapsed.Seconds:00}"
        : $"{elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s";
}
