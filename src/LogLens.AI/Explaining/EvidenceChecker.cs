using System.Text.RegularExpressions;
using LogLens.Core.Grouping;
using Microsoft.Extensions.AI;

namespace LogLens.AI.Explaining;

/// <summary>
/// Rates how well the log backs an explanation's likely cause (docs/evidence-check.md). The model only supplies
/// material: a quote, yes/no answers, sampled causes; the level is decided here by fixed rules.
/// </summary>
public sealed partial class EvidenceChecker(IChatClient chatClient)
{
    /// <summary>With logprobs, an answer is clear only when yes (or no) has at least this share of yes + no.</summary>
    public const double ClearShare = 0.8;

    /// <summary>How many cause-only samples the double-check asks for.</summary>
    public const int Samples = 3;

    /// <summary>Enough randomness that a guessing model lands on different causes.</summary>
    public const float SampleTemperature = 0.7f;

    private const int SampleTokenBudget = 200;

    private const int LogprobCandidates = 5;

    /// <summary>
    /// Copies the line the model pointed at (<see cref="Explanation.EvidenceLine"/>) from <paramref name="input"/>, then
    /// asks the model both ways whether that line states the cause. Returns the explanation with the quote and level.
    /// </summary>
    /// <param name="input">The labelled user message the model answered (<see cref="ProblemPrompt.Label"/>).</param>
    public async Task<Explanation> CheckAsync(string input, Explanation explanation, CancellationToken cancellationToken = default)
    {
        if (explanation.EvidenceLine <= 0)
        {
            return explanation with { Evidence = new Evidence(EvidenceLevel.Medium, "the log does not state the cause") };
        }

        if (ProblemPrompt.LabelledLine(input, explanation.EvidenceLine) is not { Length: > 0 } quote)
        {
            return explanation with { Evidence = new Evidence(EvidenceLevel.Medium, $"the model pointed at line {explanation.EvidenceLine}, which does not exist") };
        }

        var cause = explanation.LikelyCause;
        Evidence evidence;
        try
        {
            evidence = await ConfirmAsync(
                $"Line: {quote}\nClaim: {cause}\nDoes the line state this cause? Answer with exactly Yes or No.",
                $"Line: {quote}\nClaim: {cause}\nIs this cause something the line does not say? Answer with exactly Yes or No.",
                cancellationToken)
                ? new Evidence(EvidenceLevel.High, "the log states the cause")
                : new Evidence(EvidenceLevel.Medium, "the quoted line does not state the cause");
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            evidence = new Evidence(EvidenceLevel.Medium, "the check could not run");
        }

        return explanation with { EvidenceQuote = quote, Evidence = evidence };
    }

    /// <summary>
    /// Asks for <see cref="Samples"/> more causes with some randomness and compares them with the shown one. Can only
    /// lower the level. The client's exceptions go to the caller, as in <see cref="ProblemExplainer"/>.
    /// </summary>
    public async Task<Evidence> DoubleCheckAsync(ErrorGroup group, Explanation explanation, CancellationToken cancellationToken = default)
    {
        var current = explanation.Evidence ?? new Evidence(EvidenceLevel.Medium, "the log does not state the cause");
        var samples = new List<string>();
        for (var i = 0; i < Samples; i++)
        {
            var response = await chatClient.GetResponseAsync(ProblemPrompt.CauseOnly(group), SampleOptions(), cancellationToken);
            if (ExplanationReader.TryReadCause(response.Text, out var cause))
            {
                samples.Add(cause);
            }
        }

        if (samples.Count < 2)
        {
            return current with { Reason = $"{current.Reason}; double-check incomplete", DoubleChecked = true };
        }

        var groups = await GroupByMeaningAsync([explanation.LikelyCause, .. samples], cancellationToken);
        var agreeing = groups[0].Count - 1; // the shown cause opened the first group
        var alternative = groups.Skip(1).Where(g => g.Count >= 2).MaxBy(g => g.Count)?[0];

        var checkedEvidence = agreeing == samples.Count
            ? current with { Reason = $"{current.Reason}; all {samples.Count} samples agree" }
            : agreeing > 0
                ? new Evidence(Lower(current.Level), $"{agreeing} of {samples.Count} samples agree with this cause")
                : new Evidence(EvidenceLevel.Low, $"none of {samples.Count} samples agrees with this cause");
        return checkedEvidence with { DoubleChecked = true, AlternativeCause = alternative };
    }

    /// <summary>
    /// Sorts causes into groups of the same meaning: each cause is compared with the first cause of each group and
    /// joins the first that matches, or opens a new group.
    /// </summary>
    private async Task<List<List<string>>> GroupByMeaningAsync(IReadOnlyList<string> causes, CancellationToken cancellationToken)
    {
        var groups = new List<List<string>>();
        foreach (var cause in causes)
        {
            List<string>? match = null;
            foreach (var group in groups)
            {
                if (await ConfirmAsync(
                    $"Cause A: {group[0]}\nCause B: {cause}\nDo A and B describe the same cause? Answer with exactly Yes or No.",
                    $"Cause A: {group[0]}\nCause B: {cause}\nDo A and B describe different causes? Answer with exactly Yes or No.",
                    cancellationToken))
                {
                    match = group;
                    break;
                }
            }

            if (match is null)
            {
                groups.Add([cause]);
            }
            else
            {
                match.Add(cause);
            }
        }

        return groups;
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

    private static EvidenceLevel Lower(EvidenceLevel level) =>
        level == EvidenceLevel.High ? EvidenceLevel.Medium : EvidenceLevel.Low;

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

    private static ChatOptions SampleOptions() => new()
    {
        Temperature = SampleTemperature,
        MaxOutputTokens = SampleTokenBudget,
        ResponseFormat = ChatResponseFormat.Json,
    };

    [GeneratedRegex(@"[A-Za-z]+")]
    private static partial Regex FirstWord();
}
