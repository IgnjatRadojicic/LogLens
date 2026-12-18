using System.Runtime.CompilerServices;
using LogLens.AI.Explaining;
using LogLens.AI.Foundry;
using LogLens.Core;
using LogLens.Core.Grouping;
using Microsoft.Extensions.AI;

namespace LogLens.Tests.AI;

/// <summary>A fake chat client answers instead of a model: it returns preset answers and keeps every request.</summary>
public class ProblemExplainerTests
{
    private const string Good =
        """{"title": "Duplicate email", "kind": "crash", "category": "database", "severity": "medium", "whatHappened": "W", "likelyCause": "L", "suggestedFix": "S", "confidence": "high"}""";

    private static readonly IReadOnlyList<ErrorGroup> SampleGroups =
        new LogAnalyzer().AnalyzeFile(Samples.Path("serilog-compact.clef")).Grouping.Groups;

    /// <summary>The sample group with the longest description: the one closest to the budget.</summary>
    private static readonly ErrorGroup BiggestGroup =
        SampleGroups.MaxBy(g => ProblemPrompt.For(g)[1].Text.Length)!;

    [Fact]
    public async Task A_good_first_answer_is_explained_in_one_attempt()
    {
        var model = new FakeChatClient(Answer(Good), Answer("No."));

        var result = await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        Assert.True(result.Succeeded);
        Assert.Equal("Duplicate email", result.Explanation.Title);
        Assert.Equal((1, null, "fake-model"), (result.Attempts, result.Error, result.ModelId));
        Assert.Same(BiggestGroup, result.Group);
        Assert.Equal(EvidenceLevel.Low, result.Explanation.Evidence?.Level); // no line: only the kind is asked about
        Assert.Equal(2, model.Requests.Count);
        Assert.EndsWith(EvidenceChecker.DeliberateQuestion, model.Requests[1].Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_explanation_is_streamed_so_stopping_ends_it_at_once()
    {
        var model = new FakeChatClient(Answer(Good), Answer("No."));

        await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        Assert.Equal((1, 2), (model.Streamed, model.Requests.Count)); // the short yes/no question is not
    }

    [Fact]
    public async Task The_line_the_model_points_at_is_copied_and_checked()
    {
        var input = ProblemPrompt.For(BiggestGroup)[1].Text;
        var number = Enumerable.Range(1, 40).First(n => ProblemPrompt.IsContent(ProblemPrompt.LabelledLine(input, n)!));
        var line = ProblemPrompt.LabelledLine(input, number)!.Trim();
        var model = new FakeChatClient(Answer(Good.Replace("}", $", \"evidenceLine\": {number}}}", StringComparison.Ordinal)), Answer("Yes."), Answer("No."));

        var result = await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        Assert.Equal((EvidenceLevel.High, line), (result.Explanation?.Evidence?.Level, result.Explanation?.EvidenceQuote));
        Assert.Equal(3, model.Requests.Count); // the answer, the line, the kind
        Assert.Contains($"Line: {line}", model.Requests[1].Messages[^1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_kind_is_asked_both_ways_about_what_was_logged_and_not_about_the_explanation()
    {
        var group = SampleGroups.Single(g => g.Example.Exception?.Type == "System.NullReferenceException");
        var explained = Good.Replace("\"L\"", "\"The model's own guess\"", StringComparison.Ordinal);
        var model = new FakeChatClient(Answer(explained), Answer("Yes."), Answer("No."));

        var result = await new ProblemExplainer(model).ExplainAsync(group);

        Assert.Equal(ProblemKind.Expected, result.Explanation?.Kind);
        var questions = model.Requests.Skip(1).Select(r => Assert.Single(r.Messages).Text).ToList();
        Assert.Equal(2, questions.Count);
        Assert.EndsWith(EvidenceChecker.DeliberateQuestion, questions[0], StringComparison.Ordinal);
        Assert.EndsWith(EvidenceChecker.BrokenQuestion, questions[1], StringComparison.Ordinal);
        Assert.All(questions, question =>
        {
            Assert.Contains(ProblemPrompt.Cut(group.Example.Message, 200), question, StringComparison.Ordinal);
            Assert.Contains("System.NullReferenceException: ", question, StringComparison.Ordinal);
            Assert.DoesNotContain("Duplicate email", question, StringComparison.Ordinal);
            Assert.DoesNotContain("The model's own guess", question, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task The_request_is_the_prompt_with_the_answer_budget_low_temperature_and_json_mode()
    {
        var model = new FakeChatClient(Answer(Good), Answer("No."));

        await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        var (messages, options) = model.Requests[0];
        Assert.Equal(ProblemPrompt.For(BiggestGroup).Select(m => (m.Role, m.Text)), messages.Select(m => (m.Role, m.Text)));
        Assert.Equal(ProblemExplainer.AnswerTokenBudget, options!.MaxOutputTokens);
        Assert.Equal(0.1f, options.Temperature);
        Assert.Same(ChatResponseFormat.Json, options.ResponseFormat);
    }

    [Fact]
    public async Task An_unreadable_answer_is_asked_again_with_the_readers_reason()
    {
        var model = new FakeChatClient(Answer("The email already exists."), Answer(Good), Answer("No."));

        var result = await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Attempts);
        var retry = model.Requests[1].Messages;
        Assert.Equal(ProblemPrompt.Instructions, retry[0].Text);
        Assert.EndsWith(
            "\n\nYour previous answer could not be read: The answer contains no JSON object. Answer with only the JSON object.",
            retry[1].Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_cut_off_at_its_limit_is_asked_again_to_be_shorter()
    {
        var model = new FakeChatClient(Answer(Good[..80], ChatFinishReason.Length), Answer(Good), Answer("No."));

        await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        Assert.EndsWith(
            "Your previous answer was cut off at its length limit. Keep every field to one or two sentences and answer with only the JSON object.",
            model.Requests[1].Messages[1].Text,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Two_unreadable_answers_give_a_failed_result_with_the_last_reason()
    {
        var model = new FakeChatClient(Answer("no json"), Answer("""{"title": "T"}"""), Answer(Good));

        var result = await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        Assert.False(result.Succeeded);
        Assert.Null(result.Explanation);
        Assert.Equal(2, result.Attempts);
        Assert.Equal("The answer's JSON has no text for logShows, likelyCause, suggestedFix.", result.Error);
        Assert.Equal(2, model.Requests.Count);
    }

    [Fact]
    public async Task The_retry_note_fits_inside_the_prompt_budget_even_for_the_biggest_group()
    {
        var longReason = "The answer's JSON is invalid: " + new string('x', 1000);
        var model = new FakeChatClient(Answer("{ broken " + longReason + " }"), Answer(Good), Answer("No."));

        await new ProblemExplainer(model).ExplainAsync(BiggestGroup);

        var retry = model.Requests[1].Messages;
        Assert.True(retry.Sum(m => ProblemPrompt.EstimateTokens(m.Text!)) <= ProblemPrompt.PromptTokenBudget);
    }

    [Fact]
    public void Prompt_and_answer_together_stay_inside_what_a_4_gb_gpu_holds() =>
        Assert.True(ProblemPrompt.PromptTokenBudget + ProblemExplainer.AnswerTokenBudget <= FoundryLocalBackend.TokenBudget);

    [Fact]
    public async Task A_model_that_cannot_be_reached_is_the_callers_problem()
    {
        var model = new FakeChatClient(new HttpRequestException("Connection refused (127.0.0.1:51735)"));

        await Assert.ThrowsAsync<HttpRequestException>(() => new ProblemExplainer(model).ExplainAsync(BiggestGroup));
    }

    [Fact]
    public async Task Cancelling_reaches_the_model_and_ends_the_call()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ProblemExplainer(new FakeChatClient(Answer(Good))).ExplainAsync(BiggestGroup, cancelled.Token));
    }

    [Fact]
    public async Task The_real_token_counts_of_the_last_answer_are_kept()
    {
        var counted = Answer(Good);
        counted.Usage = new UsageDetails { InputTokenCount = 908, OutputTokenCount = 217 };

        var result = await new ProblemExplainer(new FakeChatClient(Answer("no json"), counted, Answer("No."))).ExplainAsync(BiggestGroup);

        Assert.Equal(2, result.Attempts);
        Assert.Equal(908, result.InputTokens);
        Assert.Equal(217, result.OutputTokens);
    }

    private static ChatResponse Answer(string text, ChatFinishReason? finish = null) =>
        new(new ChatMessage(ChatRole.Assistant, text)) { FinishReason = finish ?? ChatFinishReason.Stop, ModelId = "fake-model" };

    /// <summary>Answers in order, or throws; records what it was asked.</summary>
    private sealed class FakeChatClient : IChatClient
    {
        private readonly Queue<object> _answers;

        public FakeChatClient(params object[] answers) => _answers = new Queue<object>(answers);

        public List<(IReadOnlyList<ChatMessage> Messages, ChatOptions? Options)> Requests { get; } = [];

        /// <summary>How many of the requests were streamed.</summary>
        public int Streamed { get; private set; }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(([.. messages], options));
            return _answers.Dequeue() switch
            {
                ChatResponse response => Task.FromResult(response),
                Exception exception => Task.FromException<ChatResponse>(exception),
                var other => throw new InvalidOperationException($"Unexpected fake answer {other}."),
            };
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Streamed++;
            var response = await GetResponseAsync(messages, options, cancellationToken);
            foreach (var update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
