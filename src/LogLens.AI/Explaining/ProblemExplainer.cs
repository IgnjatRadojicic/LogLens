using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using LogLens.Core.Grouping;
using Microsoft.Extensions.AI;

namespace LogLens.AI.Explaining;

/// <summary>
/// Explains one problem group with a model: builds the prompt (<see cref="ProblemPrompt"/>), asks the model, reads the
/// answer (<see cref="ExplanationReader"/>), and asks once more when the answer cannot be read. It knows nothing about
/// Foundry Local or Phi Silica: any <see cref="IChatClient"/> works.
/// </summary>
/// <remarks>
/// Only an unreadable answer becomes a failed <see cref="ExplanationResult"/>. When the model cannot be reached at
/// all (the host stopped, a timeout), the client's exception goes to the caller: every further group would fail the
/// same way, so the caller should stop instead of collecting failures. A timeout arrives as a
/// <see cref="TaskCanceledException"/> while the caller's own token is not cancelled: tell the two apart by the token.
/// </remarks>
public sealed class ProblemExplainer(IChatClient chatClient)
{
    /// <summary>
    /// The most tokens an answer may use. The example answer in explain.md is about 120 tokens, so this leaves room
    /// for wordier ones. With <see cref="ProblemPrompt.PromptTokenBudget"/> it stays inside
    /// <see cref="Foundry.FoundryLocalBackend.TokenBudget"/>.
    /// </summary>
    public const int AnswerTokenBudget = 500;

    /// <summary>The first try, plus one more when the answer cannot be read.</summary>
    private const int MaxAttempts = 2;

    /// <summary>The most characters of the reader's reason that go into the retry note.</summary>
    private const int ErrorChars = 200;

    private readonly EvidenceChecker _checker = new(chatClient);

    public async Task<ExplanationResult> ExplainAsync(ErrorGroup group, CancellationToken cancellationToken = default)
    {
        var clock = Stopwatch.StartNew();
        ChatResponse? response = null;
        string? error = null;

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            var request = attempt == 1 ? ProblemPrompt.For(group) : WithRetryNote(group, RetryNote(response!, error!));
            response = await chatClient.GetResponseAsync(request, NewOptions(), cancellationToken);

            if (ExplanationReader.TryRead(response.Text, out var explanation, out error))
            {
                var checkedExplanation = await _checker.CheckAsync(request[^1].Text, explanation, cancellationToken);
                return new ExplanationResult(group, checkedExplanation, Error: null, response.ModelId, clock.Elapsed, attempt)
                {
                    InputTokens = response.Usage?.InputTokenCount,
                    OutputTokens = response.Usage?.OutputTokenCount,
                };
            }
        }

        return new ExplanationResult(group, Explanation: null, error, response?.ModelId, clock.Elapsed, MaxAttempts)
        {
            InputTokens = response?.Usage?.InputTokenCount,
            OutputTokens = response?.Usage?.OutputTokenCount,
        };
    }

    /// <summary>Asks the model for more causes and compares them with the explanation's: see <see cref="EvidenceChecker"/>.</summary>
    public Task<Evidence> DoubleCheckAsync(ErrorGroup group, Explanation explanation, CancellationToken cancellationToken = default) =>
        _checker.DoubleCheckAsync(group, explanation, cancellationToken);

    /// <summary>
    /// Low temperature: the same group should get nearly the same explanation each time. JSON mode: Foundry's
    /// service accepts it and the answer starts with <c>{</c>. A new object per call, because ChatOptions can be changed.
    /// </summary>
    private static ChatOptions NewOptions() => new()
    {
        MaxOutputTokens = AnswerTokenBudget,
        Temperature = 0.1f,
        ResponseFormat = ChatResponseFormat.Json,
    };

    /// <summary>
    /// What went wrong, for the second try: an answer cut off at its limit gets a "be shorter" note, anything else the
    /// reader's reason.
    /// </summary>
    internal static string RetryNote(ChatResponse previous, string error) =>
        previous.FinishReason == ChatFinishReason.Length
            ? "Your previous answer was cut off at its length limit. Keep every field to one or two sentences and answer with only the JSON object."
            : $"Your previous answer could not be read: {ProblemPrompt.Cut(error, ErrorChars)} Answer with only the JSON object.";

    /// <summary>
    /// The prompt again, with the note at the end of the user message. The problem text is built that much smaller,
    /// so the whole prompt stays inside <see cref="ProblemPrompt.PromptTokenBudget"/>. Not the usual chat retry (the
    /// bad answer, then "fix it"): sending the bad answer back would cost up to <see cref="AnswerTokenBudget"/> more
    /// tokens, past the budget, and invite the model to repeat it.
    /// </summary>
    private static IReadOnlyList<ChatMessage> WithRetryNote(ErrorGroup group, string note)
    {
        var messages = ProblemPrompt.For(group, reservedTokens: ProblemPrompt.EstimateTokens(note) + 1); // + the blank line
        return [messages[0], new ChatMessage(ChatRole.User, $"{messages[1].Text}\n\n{note}")];
    }
}

/// <summary>One group's outcome: the explanation, or why the model's answers could not be read.</summary>
/// <param name="Group">The group that was explained.</param>
/// <param name="Explanation">The model's explanation; null when no answer could be read.</param>
/// <param name="Error">Why the last answer could not be read; null on success.</param>
/// <param name="ModelId">Which model answered, as the service reports it, e.g. <c>Phi-4-mini-instruct-generic-gpu:5</c>.</param>
/// <param name="Duration">All attempts together.</param>
/// <param name="Attempts">1, or 2 when the first answer could not be read.</param>
public sealed record ExplanationResult(
    ErrorGroup Group,
    Explanation? Explanation,
    string? Error,
    string? ModelId,
    TimeSpan Duration,
    int Attempts)
{
    [MemberNotNullWhen(true, nameof(Explanation))]
    public bool Succeeded => Explanation is not null;

    /// <summary>
    /// The last attempt's prompt in real tokens, as the service counted them; null when it does not say. The prompt
    /// is sized by an estimate (<see cref="ProblemPrompt.EstimateTokens"/>), and on a 4 GB GPU a prompt past the
    /// budget does not fail but runs several times slower: this shows whether the estimate held.
    /// </summary>
    public long? InputTokens { get; init; }

    /// <summary>The last attempt's answer in real tokens; null when the service does not say.</summary>
    public long? OutputTokens { get; init; }
}
