using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping;
using LogLens.Core.Logs;
using Microsoft.Extensions.AI;

namespace LogLens.AI.Explaining;

/// <summary>
/// Turns one problem group into the two messages the model gets: the instructions (<c>Prompts/explain.md</c>) and a
/// short text describing the group. The model never sees the log file, other groups or library frames: only what
/// helps it explain this one problem, within <see cref="PromptTokenBudget"/>.
/// </summary>
/// <remarks>
/// <para>
/// The text is built with generous limits first (5 lines of context, 3 messages, 5 frames, 600 characters per
/// message). When it is longer than the budget, it is built again with smaller limits, dropping the least useful
/// parts first: context, then extra messages, then frames, then long message text, then the middle of a long
/// exception chain. Facts and hints stay: they are short and the most reliable part. Only when they alone are too
/// long is the text cut at the end.
/// </para>
/// <para>
/// Tokens are estimated as characters / 3. Real tokenizers average about 4 characters a token for English and a
/// little over 3 for code and stack traces, so the estimate errs on the safe side. Ids are the exception (about 2
/// characters a token), so long ones are shortened first, and <c>ExplanationResult</c> keeps the real count.
/// </para>
/// </remarks>
public static partial class ProblemPrompt
{
    /// <summary>
    /// Instructions and problem text together, estimated. With the answer's limit (<c>ProblemExplainer</c>) it must
    /// stay inside <see cref="Foundry.FoundryLocalBackend.TokenBudget"/>, the most one request may use on a 4 GB GPU.
    /// </summary>
    public const int PromptTokenBudget = 1500;

    private const string ResourceName = "LogLens.AI.Explaining.Prompts.explain.md";

    private static readonly Lazy<string> LazyInstructions = new(() => LoadInstructions(ResourceName));

    /// <summary>From generous to minimal: the text is built with each in turn until it fits.</summary>
    private static readonly Limits[] Steps =
    [
        new(ContextLines: 5, Messages: 3, Frames: 5, MessageChars: 600),
        new(ContextLines: 3, Messages: 3, Frames: 4, MessageChars: 400),
        new(ContextLines: 2, Messages: 2, Frames: 3, MessageChars: 300),
        new(ContextLines: 0, Messages: 1, Frames: 2, MessageChars: 200),
        new(ContextLines: 0, Messages: 1, Frames: 1, MessageChars: 120),
        new(ContextLines: 0, Messages: 1, Frames: 1, MessageChars: 120, ChainLevels: 2),
    ];

    /// <summary>For <see cref="Logged"/>: enough to judge the event by, and a short question.</summary>
    private static readonly Limits LoggedLimits = new(ContextLines: 0, Messages: 1, Frames: 0, MessageChars: 200, ChainLevels: 3);

    /// <summary>The system message: <c>Prompts/explain.md</c>, built into this DLL.</summary>
    public static string Instructions => LazyInstructions.Value;

    /// <summary>The messages for one group: the instructions, then the group's description in the space left.</summary>
    /// <param name="group">The problem group to describe.</param>
    /// <param name="reservedTokens">
    /// Room kept free inside <see cref="PromptTokenBudget"/> for text the caller adds to the user message, such as
    /// <c>ProblemExplainer</c>'s retry note.
    /// </param>
    public static IReadOnlyList<ChatMessage> For(ErrorGroup group, int reservedTokens = 0) =>
    [
        new(ChatRole.System, Instructions),
        new(ChatRole.User, Label(
            Describe(group, PromptTokenBudget - EstimateTokens(Instructions) - LabelTokens - reservedTokens),
            labelDetails: group.Example.Exception is not null)),
    ];

    /// <summary>Room for the [n] labels: about 2 estimated tokens on each of up to 40 lines.</summary>
    private const int LabelTokens = 80;

    /// <summary>
    /// Puts "[1] ", "[2] " … before each content line, so the model can point at a line by its number. Section headers
    /// ("Exception chain:") get none: they never state a cause, and the model picked them in place of the line below.
    /// </summary>
    /// <param name="text">The group's description.</param>
    /// <param name="labelDetails">
    /// Whether details about the group ("Occurrences: 4") get a number. With an exception, picking one means the model
    /// found no line for its cause. Without one, the model picks them out of habit, even when the message states the cause.
    /// </param>
    public static string Label(string text, bool labelDetails = true)
    {
        var number = 0;
        return string.Join('\n', text.Split('\n').Select(line => line.Trim().Length == 0 || IsHeader(line) || (!labelDetails && !IsContent(line)) ? line : $"[{++number}] {line}"));
    }

    /// <summary>A section header of <see cref="Describe"/>: not indented, not a list item, ending in a colon.</summary>
    private static bool IsHeader(string line) =>
        !char.IsWhiteSpace(line[0]) && !line.StartsWith("- ", StringComparison.Ordinal) && line.TrimEnd().EndsWith(':');

    /// <summary>
    /// Whether a line is something that was logged or read from it: list items and indented lines. Details about the
    /// group ("Level: Error", "Occurrences: 4") start at the edge, and none of them can back a cause.
    /// </summary>
    internal static bool IsContent(string line) =>
        line.Length > 0 && (char.IsWhiteSpace(line[0]) || line.StartsWith("- ", StringComparison.Ordinal));

    /// <summary>Whether a line is a stack frame: it says where the code failed, never why.</summary>
    internal static bool IsFrame(string line) => line.StartsWith("  at ", StringComparison.Ordinal);

    /// <summary>Line [<paramref name="number"/>] of a labelled text, without its label but with its indent; null when there is none.</summary>
    public static string? LabelledLine(string text, int number)
    {
        var label = $"[{number}] ";
        return text.Split('\n').FirstOrDefault(line => line.StartsWith(label, StringComparison.Ordinal))?[label.Length..].TrimEnd();
    }

    /// <summary>Only what the group's first event logged, its message and exception chain: the text the kind check asks about.</summary>
    internal static string Logged(ErrorGroup group)
    {
        var text = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(group.Example.Message))
        {
            text.AppendLine($"Message: {Cut(group.Example.Message, LoggedLimits.MessageChars)}");
        }

        if (group.Example.Exception is { } exception)
        {
            AppendChain(text, exception, LoggedLimits);
        }

        return text.ToString().ReplaceLineEndings("\n").TrimEnd();
    }

    /// <summary>
    /// The group as text, within <paramref name="tokenBudget"/> estimated tokens. When even the smallest limits do
    /// not fit, the text is cut at the end, where the least important parts are.
    /// </summary>
    public static string Describe(ErrorGroup group, int tokenBudget)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(tokenBudget, 50);

        var text = "";
        foreach (var limits in Steps)
        {
            text = Describe(group, limits);
            if (EstimateTokens(text) <= tokenBudget)
            {
                return text;
            }
        }

        const string cutNote = "\n(cut to fit)";
        return Prefix(text, tokenBudget * 3 - cutNote.Length) + cutNote;
    }

    /// <summary>Characters / 3, rounded up: a safe estimate for English, code and stack traces.</summary>
    public static int EstimateTokens(string text) => (text.Length + 2) / 3;

    private static string Describe(ErrorGroup group, Limits limits)
    {
        var example = group.Example;
        var text = new StringBuilder();

        text.AppendLine(example.Exception is null ? "Problem group: logged message, no exception" : "Problem group: exception");
        text.AppendLine(group.HighestLevel switch
        {
            null => "Level: not written by this log format",
            { } level when group.Count > 1 => $"Level: {level} (highest seen)",
            { } level => $"Level: {level}",
        });

        if (group.Categories.Count > 0)
        {
            var more = group.Categories.Count > 3 ? $" and {group.Categories.Count - 3} more" : "";
            text.AppendLine($"Logged by: {string.Join(", ", group.Categories.Take(3))}{more}");
        }

        text.AppendLine(Occurrences(group));

        if (example.MessageTemplate is { } template)
        {
            text.AppendLine("Message pattern:");
            text.AppendLine($"- {Cut(template, limits.MessageChars)}");
        }

        // A message without values reads exactly like its pattern: no need to send it twice.
        var messages = group.Messages
            .Where(m => !string.IsNullOrWhiteSpace(m) && m != example.MessageTemplate)
            .Take(limits.Messages)
            .ToList();
        if (messages.Count > 0)
        {
            text.AppendLine(group.Messages.Count > 1 ? $"Messages ({messages.Count} that differ):" : "Message:");
            messages.ForEach(m => text.AppendLine($"- {Cut(m, limits.MessageChars)}"));
        }

        if (example.Exception is { } exception)
        {
            AppendChain(text, exception, limits);
        }

        AppendList(text, "Facts:", group.Facts);
        AppendList(text, "Hints:", group.Hints);

        if (example.Exception is { } withFrames)
        {
            AppendFrames(text, withFrames, limits.Frames);
        }

        // Only a connection failure's group gathers several callers; the frames above are the first one's.
        if (group.Places.Count > 1)
        {
            AppendList(text, $"The same failure came from {group.Places.Count} methods of your code:", group.Places);
        }

        AppendContext(text, example, limits);
        return text.ToString().TrimEnd();
    }

    /// <summary>
    /// What was logged just before the group's first event. Requests run side by side, so the last lines are often
    /// another request's, and the model blends them into its story. So only lines that share a value with the event
    /// (an order id, a GUID, an email...) are shown, and the section is left out when no line does.
    /// </summary>
    private static void AppendContext(StringBuilder text, LogEvent example, Limits limits)
    {
        if (limits.ContextLines == 0)
        {
            return;
        }

        var values = EventValues(example);
        var lines = example.ContextBefore.Where(line => MessageNormalizer.Values(line).Overlaps(values)).TakeLast(limits.ContextLines).ToList();
        if (lines.Count > 0)
        {
            var mentioned = lines.SelectMany(MessageNormalizer.Values).Where(values.Contains).Distinct(StringComparer.OrdinalIgnoreCase).Take(3);
            text.AppendLine($"Logged just before the first one, mentioning {string.Join(", ", mentioned.Select(ShortenIds))}:");
            lines.ForEach(line => text.AppendLine($"- {Cut(line, limits.MessageChars)}"));
        }
    }

    /// <summary>The values in the event's message and in the messages of its exception chain.</summary>
    private static HashSet<string> EventValues(LogEvent logEvent)
    {
        var values = new HashSet<string>(MessageNormalizer.Values(logEvent.Message), StringComparer.OrdinalIgnoreCase);
        for (var exception = logEvent.Exception; exception is not null; exception = exception.Inner)
        {
            values.UnionWith(MessageNormalizer.Values(exception.Message));
        }

        return values;
    }

    /// <summary>"Occurrences: 37, first 2026-12-15 09:14:02, last 2026-12-15 11:52:19", times as the log wrote them.</summary>
    private static string Occurrences(ErrorGroup group)
    {
        var line = $"Occurrences: {group.Count}";
        if (group.FirstSeen is { } first)
        {
            line += group.LastSeen is { } last && last != first
                ? $", first {Time(first)}, last {Time(last)}"
                : $", at {Time(first)}";
        }

        return line;

        static string Time(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Each exception of the chain on its own line, outermost first, with its data (SqlState, ConstraintName...) and
    /// up to two more inner exceptions of an AggregateException. A chain longer than
    /// <see cref="Limits.ChainLevels"/> loses its middle: the outermost says what failed, the innermost usually why.
    /// </summary>
    private static void AppendChain(StringBuilder text, ExceptionInfo outermost, Limits limits)
    {
        var chain = new List<ExceptionInfo>();
        for (var exception = outermost; exception is not null; exception = exception.Inner)
        {
            chain.Add(exception);
        }

        text.AppendLine("Exception chain:");
        for (var i = 0; i < chain.Count; i++)
        {
            if (chain.Count > limits.ChainLevels && i == limits.ChainLevels - 1)
            {
                var skipped = chain.Count - limits.ChainLevels;
                text.AppendLine($"  -> … {skipped} more exception{(skipped == 1 ? "" : "s")} in between");
                i = chain.Count - 1;
            }

            AppendException(text, chain[i], i == 0 ? "  " : "  -> ", limits);
        }
    }

    private static void AppendException(StringBuilder text, ExceptionInfo exception, string prefix, Limits limits)
    {
        text.AppendLine($"{prefix}{exception.Type}: {Cut(exception.Message, limits.MessageChars)}");

        // Npgsql repeats its message in the data (MessageText, Detail...): keep only what the message lacks.
        var data = exception.Data.Where(pair => !exception.Message.Contains(pair.Value, StringComparison.Ordinal)).ToList();
        if (data.Count > 0)
        {
            var pairs = string.Join(", ", data.Select(pair => $"{pair.Key}={pair.Value}"));
            text.AppendLine($"     data: {Cut(pairs, limits.MessageChars)}");
        }

        foreach (var other in exception.AggregateInners.Take(2))
        {
            text.AppendLine($"     also inside: {other.Type}: {Cut(other.Message, limits.MessageChars)}");
        }
    }

    /// <summary>
    /// The app's own frames, nearest the cause first: the innermost exception's, then each outer one's. Library frames
    /// (EF Core, Npgsql, ASP.NET Core) only when the app has none at all, so the model still sees where it broke.
    /// </summary>
    private static void AppendFrames(StringBuilder text, ExceptionInfo outermost, int count)
    {
        var chain = new List<ExceptionInfo>();
        for (var exception = outermost; exception is not null; exception = exception.Inner)
        {
            chain.Insert(0, exception); // innermost first
        }

        var inApp = chain.SelectMany(e => e.InAppFrames).DistinctBy(f => (f.Method, f.File, f.Line)).Take(count).ToList();
        if (inApp.Count > 0)
        {
            text.AppendLine("Your code, nearest the cause first:");
            inApp.ForEach(frame => text.AppendLine($"  {Frame(frame)}"));
            return;
        }

        var library = chain.FirstOrDefault(e => e.Frames.Count > 0)?.Frames.Take(count).ToList() ?? [];
        if (library.Count > 0)
        {
            text.AppendLine("Top frames (none are from your app's code):");
            library.ForEach(frame => text.AppendLine($"  {Frame(frame)}"));
        }
    }

    /// <summary>"at Shop.Api.Users.UserService.RegisterAsync(RegisterRequest request) in UserService.cs:line 42".</summary>
    private static string Frame(FrameInfo frame)
    {
        var where = frame.File is null ? "" : $" in {Path.GetFileName(frame.File)}{(frame.Line is { } line ? $":line {line}" : "")}";
        return $"at {frame.Method}({frame.Parameters}){where}";
    }

    private static void AppendList(StringBuilder text, string title, IReadOnlyList<string> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.AppendLine(title);
        foreach (var item in items)
        {
            text.AppendLine($"- {item}");
        }
    }

    /// <summary>
    /// One line, at most <paramref name="maxChars"/> long: runs of spaces and line breaks become one space, and long
    /// ids are shortened (<see cref="ShortenIds"/>).
    /// </summary>
    internal static string Cut(string text, int maxChars)
    {
        var line = Whitespace().Replace(ShortenIds(text), " ").Trim();
        return line.Length <= maxChars ? line : Prefix(line, maxChars - 1).TrimEnd() + "…";
    }

    /// <summary>
    /// Long ids shortened to their first 8 characters and "…". The model only needs to tell them apart, and they are
    /// the costliest text per character: a GUID is about 20 tokens, a JWT hundreds, far more than characters / 3.
    /// Shortened: GUIDs, hex runs of 16 or more (hashes, trace ids), and runs of 32 or more base64 characters that
    /// mix digits with both cases (tokens, keys; a long name without digits stays).
    /// </summary>
    internal static string ShortenIds(string text) =>
        LongIdRegex().Replace(text, id => id.Groups["base64"].Success && !LooksRandom(id.Value) ? id.Value : id.Value[..8] + "…");

    private static bool LooksRandom(string run) =>
        run.Any(char.IsAsciiDigit) && run.Any(char.IsAsciiLetterUpper) && run.Any(char.IsAsciiLetterLower);

    /// <summary>The first <paramref name="length"/> characters, one fewer when the cut would split an emoji's surrogate pair.</summary>
    private static string Prefix(string text, int length) =>
        length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    // A GUID; a hex run of 16 or more with a digit; a base64 run of 32 or more. "/" is left out of the base64 run so
    // a long path stays whole: a token is cut into pieces at its slashes, and most pieces are still long.
    [GeneratedRegex(@"\b[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\b|\b(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{16,}\b|(?<base64>(?<![A-Za-z0-9+])[A-Za-z0-9+]{32,}={0,2})")]
    private static partial Regex LongIdRegex();

    private static string LoadInstructions(string resourceName)
    {
        using var stream = typeof(ProblemPrompt).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"The resource {resourceName} is missing from LogLens.AI.dll.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    }

    /// <summary>How much of each part goes into the text.</summary>
    /// <param name="ChainLevels">The most exceptions of the chain shown; the ones in between are counted instead.</param>
    private sealed record Limits(int ContextLines, int Messages, int Frames, int MessageChars, int ChainLevels = int.MaxValue);
}
