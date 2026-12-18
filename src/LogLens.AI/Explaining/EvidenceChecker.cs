using System.Text.RegularExpressions;
using LogLens.Core.Grouping;
using Microsoft.Extensions.AI;

namespace LogLens.AI.Explaining;

/// <summary>
/// Rates how well the log backs an explanation's likely cause. The model only supplies material: a line number and
/// yes/no answers; the level is decided here by fixed rules. The kind check (<see cref="CheckKindAsync"/>) works the
/// same way.
/// </summary>
public sealed partial class EvidenceChecker(IChatClient chatClient)
{
    /// <summary>With logprobs, an answer is clear only when yes (or no) has at least this share of yes + no.</summary>
    public const double ClearShare = 0.8;

    /// <summary>The evidence check's question, asked below the line and one sentence of the cause.</summary>
    internal const string StatedQuestion = "Does the line state this cause? Answer with exactly No or Yes.";

    /// <summary>The kind check's question, asked below what was logged; a clear yes is needed for expected.</summary>
    internal const string DeliberateQuestion = "Does this report a deliberate limit or check doing its job? Answer with exactly No or Yes.";

    /// <summary>The opposite of <see cref="DeliberateQuestion"/>; a clear no is needed for expected.</summary>
    internal const string BrokenQuestion = "Does this report that something broke or went wrong? Answer with exactly No or Yes.";

    private const int LogprobCandidates = 5;

    /// <summary>
    /// Copies the line the model pointed at (<see cref="Explanation.EvidenceLine"/>) from <paramref name="input"/> and
    /// rates the cause: Low when that is no line of what was logged, High when the cause is worded as a fact and the
    /// line states every sentence of it, Medium otherwise. Returns the explanation with the quote and level.
    /// </summary>
    /// <param name="input">The labelled user message the model answered (<see cref="ProblemPrompt.Label"/>).</param>
    public async Task<Explanation> CheckAsync(string input, Explanation explanation, CancellationToken cancellationToken = default)
    {
        Explanation Rated(EvidenceLevel level, string reason) => explanation with { Evidence = new Evidence(level, reason) };

        if (explanation.EvidenceLine <= 0)
        {
            return Rated(EvidenceLevel.Low, "nothing in the log backs this cause: the model found no line for it");
        }

        if (ProblemPrompt.LabelledLine(input, explanation.EvidenceLine) is not { } line)
        {
            return Rated(EvidenceLevel.Low, $"nothing in the log backs this cause: the model pointed at line {explanation.EvidenceLine}, which does not exist");
        }

        if (!ProblemPrompt.IsContent(line))
        {
            return Rated(EvidenceLevel.Low, "nothing in the log backs this cause: the model pointed at a detail about the group, not at what was logged");
        }

        explanation = explanation with { EvidenceQuote = line.Trim() };
        if (ProblemPrompt.IsFrame(line))
        {
            return Rated(EvidenceLevel.Medium, "the log shows where it failed, but not this cause");
        }

        if (Hedge().IsMatch(explanation.LikelyCause))
        {
            return Rated(EvidenceLevel.Medium, "the model itself words this cause as a guess");
        }

        try
        {
            return await StatesAsync(explanation.EvidenceQuote, explanation.LikelyCause, cancellationToken)
                ? Rated(EvidenceLevel.High, "the log states the cause")
                : Rated(EvidenceLevel.Medium, "the log shows the problem, but not this cause");
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return Rated(EvidenceLevel.Medium, "the check could not run");
        }
    }

    /// <summary>
    /// True when the line states every sentence of the cause. One question per sentence, so a true first half cannot
    /// carry a guess in the second along with it; stops at the first sentence without a clear yes.
    /// </summary>
    private async Task<bool> StatesAsync(string line, string cause, CancellationToken cancellationToken)
    {
        foreach (var sentence in SentenceEnd().Split(cause.Trim()))
        {
            if (await AskAsync($"Line: {line}\nClaim: {sentence}\n{StatedQuestion}", cancellationToken) != true)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Asks the model both ways whether what was logged is deliberate behavior, and sets <see cref="ProblemKind.Expected"/>
    /// only when both answers are clear. Otherwise, or when a question fails, the kind stays as the model wrote it.
    /// </summary>
    public async Task<Explanation> CheckKindAsync(ErrorGroup group, Explanation explanation, CancellationToken cancellationToken = default)
    {
        if (explanation.Kind == ProblemKind.Expected)
        {
            return explanation;
        }

        // the log's own words, not the model's explanation: otherwise it would only confirm itself
        var logged = $"A .NET application logged this:\n{ProblemPrompt.Logged(group)}\n\n";
        try
        {
            return await ConfirmAsync(logged + DeliberateQuestion, logged + BrokenQuestion, cancellationToken)
                ? explanation with { Kind = ProblemKind.Expected }
                : explanation;
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return explanation;
        }
    }

    /// <summary>True only for a clear yes to <paramref name="question"/> and a clear no to its opposite.</summary>
    private async Task<bool> ConfirmAsync(string question, string opposite, CancellationToken cancellationToken) =>
        await AskAsync(question, cancellationToken) == true && await AskAsync(opposite, cancellationToken) == false;

    /// <summary>True for a clear yes, false for a clear no, null for anything else.</summary>
    private async Task<bool?> AskAsync(string question, CancellationToken cancellationToken)
    {
        var response = await chatClient.GetResponseAsync(question, YesNoOptions(), cancellationToken);
        if (YesShare(response) is { } share)
        {
            return share >= ClearShare ? true : share <= 1 - ClearShare ? false : null;
        }

        return FirstWord().Match(response.Text).Value.ToLowerInvariant() switch
        {
            "yes" => true,
            "no" => false,
            _ => null,
        };
    }

    /// <summary>
    /// P(yes) / (P(yes) + P(no)) at the first answer token, from the backend's logprobs; null when it sent none
    /// (Foundry Local so far, Phi Silica always) or neither word was among the candidates.
    /// </summary>
    private static double? YesShare(ChatResponse response)
    {
        if (response.RawRepresentation is not OpenAI.Chat.ChatCompletion completion
            || completion.ContentTokenLogProbabilities.Count == 0)
        {
            return null;
        }

        var candidates = completion.ContentTokenLogProbabilities[0].TopLogProbabilities;
        double Share(string word) => candidates
            .Where(c => c.Token.Trim().Equals(word, StringComparison.OrdinalIgnoreCase))
            .Sum(c => Math.Exp(c.LogProbability));

        var yes = Share("yes");
        var no = Share("no");
        return yes + no > 0 ? yes / (yes + no) : null;
    }

    /// <summary>Deterministic, two tokens ("Yes."), with logprobs where the backend is OpenAI-style.</summary>
    private static ChatOptions YesNoOptions() => new()
    {
        Temperature = 0,
        MaxOutputTokens = 2,
        RawRepresentationFactory = _ => new OpenAI.Chat.ChatCompletionOptions
        {
            IncludeLogProbabilities = true,
            TopLogProbabilityCount = LogprobCandidates,
        },
    };

    // Asked about a hedged cause, the model answers Yes far too often: it was behind most of the wrong Highs.
    // "could not" is no hedge: "the app could not reach Redis" is a plain statement.
    [GeneratedRegex(@"\b(likely|possibly|probably|perhaps|may|might|could(?! not\b)|suggests?|appears?|seems?)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Hedge();

    // a full stop inside a name, number or path has no space after it
    [GeneratedRegex(@"(?<=[.!?])\s+(?=\p{Lu})")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"[A-Za-z]+")]
    private static partial Regex FirstWord();
}
