using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using LogLens.AI.Explaining;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping;
using LogLens.Core.Logs;

namespace LogLens.App.ViewModels;

/// <summary>Where a group stands with the model.</summary>
public enum ExplainState
{
    /// <summary>Not asked: the model is off, or the queue was stopped before reaching it.</summary>
    NotExplained,

    /// <summary>In the queue.</summary>
    Waiting,

    /// <summary>The model is answering now.</summary>
    Explaining,

    /// <summary>Explained, by the model now or from the cache.</summary>
    Explained,

    /// <summary>The model's answers could not be read, or the model stopped: only LogLens's own facts are shown.</summary>
    Failed,
}

/// <summary>
/// One error group as the app shows it: a row in Error Groups, a document, the Properties grid and the bottom tool
/// windows all read from here. Everything except the explanation is worked out once, from Core's group.
/// </summary>
public sealed partial class GroupItem : ObservableObject
{
    public GroupItem(MergedGroup merged)
    {
        Merged = merged;
        var group = merged.Group;
        var example = group.Example;
        var exception = example.Exception;

        Number = merged.Number;
        ExceptionTitle = exception is null
            ? FirstLine(example.Message)
            : $"{ShortType(exception.Innermost.Type)}: {FirstLine(exception.Innermost.Message)}";
        TypeName = exception is null ? (example.Level?.ToString() ?? "Message") : ShortType(exception.Innermost.Type);
        Frames = BuildFrames(NearestWithFrames(exception));
        Chain = BuildChain(exception);
        LinesBefore = example.ContextBefore;
        Facts = [.. group.Facts, .. group.Hints.Select(hint => "Hint: " + hint), .. DataFacts(exception)];
    }

    public MergedGroup Merged { get; }

    public ErrorGroup Group => Merged.Group;

    public Fingerprint Fingerprint => Group.Fingerprint;

    /// <summary>1-based rank, as in the CLI's table.</summary>
    public int Number { get; }

    /// <summary>"SqlException: Timeout expired" — the title until the model gives a better one.</summary>
    public string ExceptionTitle { get; }

    /// <summary>The innermost exception's short type name, or the level for a group without exception.</summary>
    public string TypeName { get; }

    public IReadOnlyList<FrameRow> Frames { get; }

    public IReadOnlyList<ChainRow> Chain { get; }

    public IReadOnlyList<string> LinesBefore { get; }

    public IReadOnlyList<string> Facts { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title), nameof(Category), nameof(Badges), nameof(HasExplanation), nameof(Properties))]
    [NotifyPropertyChangedFor(nameof(EvidenceText), nameof(EvidenceQuote), nameof(HasEvidenceQuote), nameof(AlternativeText), nameof(HasAlternative), nameof(CanDoubleCheck), nameof(CauseHeading))]
    public partial Explanation? Explanation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EvidenceText), nameof(CanDoubleCheck))]
    public partial bool IsDoubleChecking { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWaiting), nameof(IsExplaining), nameof(IsFailed), nameof(IsNotExplained), nameof(StateGlyph), nameof(Properties))]
    public partial ExplainState State { get; set; }

    /// <summary>Why the explanation failed, in words for the user.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Properties))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Properties), nameof(Meta))]
    public partial string? ModelId { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Properties), nameof(Meta))]
    public partial bool FromCache { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Properties))]
    public partial ExplanationResult? Result { get; set; }

    public string Title => Explanation?.Title ?? ExceptionTitle;

    /// <summary>The model's category; null until explained.</summary>
    public string? Category => Explanation?.Category;

    public bool HasExplanation => Explanation is not null;

    public bool IsWaiting => State == ExplainState.Waiting;

    public bool IsExplaining => State == ExplainState.Explaining;

    public bool IsFailed => State == ExplainState.Failed;

    public bool IsNotExplained => State == ExplainState.NotExplained;

    /// <summary>"High · crash · database · evidence medium".</summary>
    public string Badges => Explanation is { } e
        ? $"{e.Severity} · {KindText(e.Kind)} · {e.Category}" + (e.Evidence is { } evidence ? $" · evidence {evidence.Level.ToString().ToLowerInvariant()}" : "")
        : "";

    /// <summary>"Medium: the quoted line does not state the cause (double-checked)".</summary>
    public string EvidenceText => IsDoubleChecking
        ? "Double-checking: asking the model 3 more times…"
        : Explanation?.Evidence is { } e ? $"{e.Level}: {e.Reason}{(e.DoubleChecked ? " (double-checked)" : "")}" : "";

    /// <summary>"Likely cause" only when the log states it; otherwise the model's cause is shown as a possibility.</summary>
    public string CauseHeading => Explanation?.Evidence is { Level: not EvidenceLevel.High }
        ? "Possible cause (not shown in the log)"
        : "Likely cause";

    /// <summary>The text the model copied from the log as its evidence.</summary>
    public string EvidenceQuote => Explanation?.EvidenceQuote ?? "";

    public bool HasEvidenceQuote => EvidenceQuote.Length > 0;

    /// <summary>The cause most double-check samples agreed on, when it is not the shown one.</summary>
    public string AlternativeText => Explanation?.Evidence?.AlternativeCause is { } cause ? $"Most samples say instead: {cause}" : "";

    public bool HasAlternative => AlternativeText.Length > 0;

    public bool CanDoubleCheck => Explanation?.Evidence is { DoubleChecked: false } && !IsDoubleChecking;

    /// <summary>"14 events · 09:12 → 11:48 · lines 220–1,180".</summary>
    public string Meta
    {
        get
        {
            var parts = new List<string> { Group.Count == 1 ? "1 event" : $"{Group.Count:N0} events" };
            if (Group.FirstSeen is { } first)
            {
                parts.Add(Group.LastSeen is { } last && last != first ? $"{Time(first)} → {Time(last)}" : Time(first));
            }

            parts.Add(Group.FirstLine == Group.LastLine ? $"line {Group.FirstLine:N0}" : $"lines {Group.FirstLine:N0}–{Group.LastLine:N0}");
            if (FromCache)
            {
                parts.Add("from cache");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>Error Groups' level icon: error, warning or info.</summary>
    public string LevelGlyph => Group.HighestLevel switch
    {
        LogSeverity.Critical or LogSeverity.Error => Icons.StatusError,
        LogSeverity.Warning => Icons.StatusWarning,
        _ => Group.Example.Exception is null ? Icons.StatusInfo : Icons.StatusError,
    };

    /// <summary>The small state icon at the end of a row: clock while waiting, warning when failed, none otherwise.</summary>
    public string StateGlyph => State switch
    {
        ExplainState.Waiting => Icons.Waiting,
        ExplainState.Failed => Icons.StatusWarning,
        _ => "",
    };

    /// <summary>The Properties grid: the group's own facts, then the explanation's.</summary>
    public IReadOnlyList<PropertyRow> Properties
    {
        get
        {
            var rows = new List<PropertyRow>
            {
                PropertyRow.Header("Group"),
                new("Number", Number.ToString(CultureInfo.CurrentCulture)),
                new("Events", Group.Count.ToString("N0", CultureInfo.CurrentCulture)),
                new("Level", Group.HighestLevel?.ToString() ?? "—"),
                new("First seen", Group.FirstSeen is { } f ? f.ToString("g", CultureInfo.CurrentCulture) : "—"),
                new("Last seen", Group.LastSeen is { } l ? l.ToString("g", CultureInfo.CurrentCulture) : "—"),
                new("Lines", $"{Group.FirstLine:N0}–{Group.LastLine:N0}"),
                new("Duplicates skipped", Group.DuplicatesSkipped.ToString("N0", CultureInfo.CurrentCulture)),
                new("Logger", Group.Categories.Count == 0 ? "—" : string.Join(", ", Group.Categories)),
                new("Fingerprint", $"{Fingerprint.Id} ({Fingerprint.Kind})"),
                PropertyRow.Header("Explanation"),
                new("State", StateText()),
            };

            if (Explanation is { } e)
            {
                rows.Add(new("Severity", e.Severity.ToString()));
                rows.Add(new("Kind", KindText(e.Kind)));
                rows.Add(new("Category", e.Category));
                if (e.Evidence is { } evidence)
                {
                    rows.Add(new("Evidence", evidence.Level.ToString()));
                    rows.Add(new("Evidence reason", evidence.Reason));
                    rows.Add(new("Double-checked", evidence.DoubleChecked ? "Yes" : "No"));
                }
            }

            if (ModelId is not null)
            {
                rows.Add(new("Model", ModelId));
            }

            if (Result is { } r)
            {
                rows.Add(new("Time", $"{r.Duration.TotalSeconds:N1} s"));
                rows.Add(new("Attempts", r.Attempts.ToString(CultureInfo.CurrentCulture)));
                if (r.InputTokens is { } input && r.OutputTokens is { } output)
                {
                    rows.Add(new("Tokens", $"{input:N0} in, {output:N0} out"));
                }
            }

            if (Error is not null)
            {
                rows.Add(new("Error", Error));
            }

            return rows;
        }
    }

    /// <summary>Text the search box matches: titles, type, messages and category.</summary>
    public bool Matches(string search) =>
        Title.Contains(search, StringComparison.OrdinalIgnoreCase)
        || ExceptionTitle.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (Category?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
        || Group.Messages.Any(m => m.Contains(search, StringComparison.OrdinalIgnoreCase));

    private string StateText() => State switch
    {
        ExplainState.Waiting => "Waiting for the model",
        ExplainState.Explaining => "Explaining",
        ExplainState.Explained => FromCache ? "Explained (from cache)" : "Explained",
        ExplainState.Failed => "Facts only",
        _ => "Not explained",
    };

    internal static string KindText(ProblemKind kind) => kind switch
    {
        ProblemKind.Crash => "crash",
        ProblemKind.HandledFailure => "handled failure",
        ProblemKind.Expected => "expected",
        _ => "unknown",
    };

    private static string Time(DateTimeOffset time) => time.ToString("HH:mm:ss", CultureInfo.CurrentCulture);

    private static string FirstLine(string text)
    {
        var end = text.IndexOfAny(['\r', '\n']);
        return end < 0 ? text : text[..end];
    }

    private static string ShortType(string type) => type[(type.LastIndexOf('.') + 1)..];

    /// <summary>The innermost exception that has frames: a wrapped inner exception is often logged without its own.</summary>
    private static ExceptionInfo? NearestWithFrames(ExceptionInfo? exception)
    {
        ExceptionInfo? found = null;
        for (var current = exception; current is not null; current = current.Inner)
        {
            if (current.Frames.Count > 0)
            {
                found = current;
            }
        }

        return found;
    }

    /// <summary>The throw site's frames, top first; runs of library frames fold into one "[External Code]" row, as in Visual Studio.</summary>
    private static IReadOnlyList<FrameRow> BuildFrames(ExceptionInfo? exception)
    {
        var rows = new List<FrameRow>();
        if (exception is null)
        {
            return rows;
        }

        var external = 0;
        foreach (var frame in exception.Frames)
        {
            if (!frame.IsInApp)
            {
                external++;
                continue;
            }

            if (external > 0)
            {
                rows.Add(FrameRow.External(external));
                external = 0;
            }

            var location = frame.File is null ? "" : $"{Path.GetFileName(frame.File)}{(frame.Line is { } line ? $":{line}" : "")}";
            rows.Add(new FrameRow($"{frame.Method}({frame.Parameters})", location, IsExternal: false, IsTop: rows.Count == 0));
        }

        if (external > 0)
        {
            rows.Add(FrameRow.External(external));
        }

        return rows;
    }

    /// <summary>Outermost first, each inner exception one step in; an AggregateException's inners each get a row.</summary>
    private static IReadOnlyList<ChainRow> BuildChain(ExceptionInfo? exception)
    {
        var rows = new List<ChainRow>();
        void Add(ExceptionInfo e, int depth)
        {
            rows.Add(new ChainRow(depth, e.Type, FirstLine(e.Message)));
            foreach (var inner in e.AggregateInners)
            {
                Add(inner, depth + 1);
            }

            if (e.Inner is { } next && !e.AggregateInners.Contains(next))
            {
                Add(next, depth + 1);
            }
        }

        if (exception is not null)
        {
            Add(exception, 0);
        }

        return rows;
    }

    private static IEnumerable<string> DataFacts(ExceptionInfo? exception) =>
        exception?.Data.Select(pair => $"Exception data: {pair.Key} = {pair.Value}") ?? [];
}

/// <summary>A row of the Call Stack window.</summary>
public sealed record FrameRow(string Name, string Location, bool IsExternal, bool IsTop)
{
    public static FrameRow External(int count) =>
        new("[External Code]", count == 1 ? "1 frame" : $"{count} frames", IsExternal: true, IsTop: false);
}

/// <summary>A row of the Exception Chain window.</summary>
public sealed record ChainRow(int Depth, string Type, string Message)
{
    public Microsoft.UI.Xaml.Thickness Indent => new(Depth * 16, 0, 0, 0);
}

/// <summary>A row of the Properties grid: a category header, or a name and its value.</summary>
public sealed record PropertyRow(string Name, string Value, bool IsHeader = false)
{
    public static PropertyRow Header(string name) => new(name, "", IsHeader: true);
}
