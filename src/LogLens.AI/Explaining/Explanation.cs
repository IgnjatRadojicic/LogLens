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
/// <param name="Confidence">How sure the model is; low when the input was not enough.</param>
public sealed record Explanation(
    string Title,
    ProblemKind Kind,
    string Category,
    ProblemSeverity Severity,
    string WhatHappened,
    string LikelyCause,
    string SuggestedFix,
    Confidence Confidence)
{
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

public enum Confidence
{
    Unknown,
    Low,
    Medium,
    High,
}
