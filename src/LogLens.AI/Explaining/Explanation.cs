namespace LogLens.AI.Explaining;

/// <summary>
/// What the model says about one problem group: the fields of the JSON object <c>Prompts/explain.md</c> asks for,
/// read by <c>ExplanationReader</c>. Only the model's answer: which group it belongs to and which model wrote it are
/// kept next to it by <c>ProblemExplainer</c>.
/// </summary>
/// <param name="Title">A short name for the problem, e.g. "Duplicate email on registration".</param>
/// <param name="Kind">Whether it broke something, was handled, or is deliberate behavior.</param>
/// <param name="Category">Where the problem lives, e.g. <c>database</c>: one of <see cref="Categories"/>, or <c>other</c>.</param>
/// <param name="Severity">How much it matters, by the model's judgment.</param>
/// <param name="WhatHappened">What the log shows, in plain words.</param>
/// <param name="LikelyCause">Why it probably happens; says what is missing when the log is not enough.</param>
/// <param name="SuggestedFix">What to change, naming the method or setting.</param>
/// <param name="EvidenceLine">The [number] of the input line the model says shows the cause; 0 for none.</param>
public sealed record Explanation(
    string Title,
    ProblemKind Kind,
    string Category,
    ProblemSeverity Severity,
    string WhatHappened,
    string LikelyCause,
    string SuggestedFix,
    int EvidenceLine)
{
    /// <summary>The text of <see cref="EvidenceLine"/>, copied from the input by <c>EvidenceChecker</c>; empty for none.</summary>
    public string EvidenceQuote { get; init; } = "";

    /// <summary>How well the log backs <see cref="LikelyCause"/>, checked by <c>EvidenceChecker</c>; null until checked.</summary>
    public Evidence? Evidence { get; init; }

    /// <summary>The categories the prompt offers. A model may still answer another word; it is kept as written.</summary>
    public static readonly IReadOnlyList<string> Categories =
        ["database", "external-service", "configuration", "code-bug", "validation", "auth", "infrastructure", "other"];
}

/// <summary>What kind of problem a group is. <see cref="Unknown"/> when the model's answer named none of the others.</summary>
public enum ProblemKind
{
    Unknown,

    /// <summary>A request, job or the app failed because of it.</summary>
    Crash,

    /// <summary>The code caught it or logged an error result, and carried on.</summary>
    HandledFailure,

    /// <summary>Deliberate behavior the log reports, e.g. a warning for a password reset of an unknown email.</summary>
    Expected,
}

public enum ProblemSeverity
{
    Unknown,
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>How well the log backs a likely cause. Set by LogLens' checks, never by the model's own rating.</summary>
public enum EvidenceLevel
{
    /// <summary>Evidence against the cause: the double-check found the model contradicting itself.</summary>
    Low,

    /// <summary>Not shown that the log states the cause: the default whenever High is not proven.</summary>
    Medium,

    /// <summary>The log itself states the cause.</summary>
    High,
}

/// <summary>The checked evidence level of an explanation and why it got it.</summary>
/// <param name="Level">The level.</param>
/// <param name="Reason">Why, in a few words, e.g. "the log states the cause".</param>
public sealed record Evidence(EvidenceLevel Level, string Reason)
{
    /// <summary>True once the double-check ran.</summary>
    public bool DoubleChecked { get; init; }

    /// <summary>The cause most double-check samples agreed on, when it is not the shown one.</summary>
    public string? AlternativeCause { get; init; }
}
