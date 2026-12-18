using LogLens.AI.Backends;
using LogLens.AI.Explaining;
using LogLens.Core;
using LogLens.Core.Grouping;
using LogLens.Tests.Cli;
using Microsoft.Extensions.AI;

namespace LogLens.Tests.AI;

/// <summary>The evidence check: the quote rules in C#, and the model's yes/no answers from a fake client.</summary>
public class EvidenceCheckerTests
{
    private static readonly string Input = ProblemPrompt.Label("""
        Problem group: exception
        Exception chain:
          StackExchange.Redis.RedisConnectionException: It was not possible to connect to the redis server(s) localhost:6379/Interactive.
        Your code, nearest the cause first:
          at Shop.Api.TaskService.CreateAsync() in TaskService.cs:line 12
        Logged just before:
        - Information Shop.Api.TaskService: User 9b2259f7… creating task
        """);

    private const string RealQuote = "StackExchange.Redis.RedisConnectionException: It was not possible to connect to the redis server(s) localhost:6379/Interactive.";

    private static readonly ErrorGroup AnyGroup =
        new LogAnalyzer().AnalyzeFile(Samples.Path("serilog-compact.clef")).Grouping.Groups[0];

    private static Explanation Explained(int line) =>
        new("Redis down", ProblemKind.Crash, "infrastructure", ProblemSeverity.High, "W", "Redis is not running on localhost:6379.", "S", line);

    private static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    [Fact]
    public void Content_lines_are_labelled_and_found_by_their_number_and_headers_are_not()
    {
        Assert.StartsWith("[1] Problem group: exception", Input, StringComparison.Ordinal);
        Assert.Equal("  " + RealQuote, ProblemPrompt.LabelledLine(Input, 2)); // the indent stays
        Assert.Contains("\nException chain:\n", Input.ReplaceLineEndings("\n"), StringComparison.Ordinal); // headers get no label
        Assert.Null(ProblemPrompt.LabelledLine(Input, 9));
    }

    [Fact]
    public async Task The_pointed_at_line_is_copied_and_a_clear_yes_is_high()
    {
        var model = new FakeChatClient(Say("Yes."));

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(2));

        Assert.Equal((EvidenceLevel.High, RealQuote), (explanation.Evidence?.Level, explanation.EvidenceQuote));
        Assert.Equal(1, model.Calls);
    }

    [Theory]
    [InlineData(0, "the model found no line for it")]
    [InlineData(1, "the model pointed at a detail about the group, not at what was logged")]
    [InlineData(9, "the model pointed at line 9, which does not exist")]
    public async Task No_line_of_the_log_is_low_without_asking(int line, string why)
    {
        var model = new FakeChatClient();

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(line));

        Assert.Equal((new Evidence(EvidenceLevel.Low, $"nothing in the log backs this cause: {why}"), ""), (explanation.Evidence, explanation.EvidenceQuote));
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task A_stack_frame_is_medium_without_asking()
    {
        var model = new FakeChatClient();

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(3));

        Assert.Equal((EvidenceLevel.Medium, "at Shop.Api.TaskService.CreateAsync() in TaskService.cs:line 12"), (explanation.Evidence?.Level, explanation.EvidenceQuote));
        Assert.Equal(0, model.Calls);
    }

    [Theory]
    [InlineData("No.")]
    [InlineData("The line suggests it.")]
    public async Task Anything_but_a_clear_yes_is_medium(string answer)
    {
        var explanation = await new EvidenceChecker(new FakeChatClient(Say(answer))).CheckAsync(Input, Explained(2));

        Assert.Equal((EvidenceLevel.Medium, RealQuote), (explanation.Evidence?.Level, explanation.EvidenceQuote));
    }

    [Theory]
    [InlineData("Yes.", EvidenceLevel.High)]
    [InlineData("No.", EvidenceLevel.Medium)]
    public async Task Every_sentence_of_the_cause_must_be_stated(string second, EvidenceLevel expected)
    {
        var model = new FakeChatClient(Say("Yes."), Say(second));

        var explanation = await new EvidenceChecker(model).CheckAsync(
            Input, Explained(2) with { LikelyCause = "Redis on localhost:6379 (v7.2) did not answer. It is stopped." });

        Assert.Equal(expected, explanation.Evidence?.Level);
        Assert.Equal(2, model.Calls);
    }

    [Theory]
    [InlineData("Redis is likely down.")]
    [InlineData("Redis did not answer. It MIGHT be stopped.")]
    [InlineData("This could be a network problem.")]
    public async Task A_cause_worded_as_a_guess_is_medium_without_asking(string cause)
    {
        var model = new FakeChatClient();

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(2) with { LikelyCause = cause });

        Assert.Equal(new Evidence(EvidenceLevel.Medium, "the model itself words this cause as a guess"), explanation.Evidence);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task Could_not_is_no_guess()
    {
        var explanation = await new EvidenceChecker(new FakeChatClient(Say("Yes."))).CheckAsync(
            Input, Explained(2) with { LikelyCause = "The app could not reach Redis." });

        Assert.Equal(EvidenceLevel.High, explanation.Evidence?.Level);
    }

    [Fact]
    public void Without_an_exception_only_logged_lines_get_a_number()
    {
        const string text = "Level: Warning\nOccurrences: 1\nMessage:\n- The disk is full";

        Assert.Equal("Level: Warning\nOccurrences: 1\nMessage:\n[1] - The disk is full", ProblemPrompt.Label(text, labelDetails: false));
        Assert.Contains("[2] Occurrences: 1", ProblemPrompt.Label(text), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_check_is_medium_and_says_so()
    {
        var explanation = await new EvidenceChecker(new FakeChatClient(new TimeoutException("slow"))).CheckAsync(Input, Explained(2));

        Assert.Equal(new Evidence(EvidenceLevel.Medium, "the check could not run"), explanation.Evidence);
    }

    [Theory]
    [InlineData(ProblemKind.Crash)]
    [InlineData(ProblemKind.HandledFailure)]
    [InlineData(ProblemKind.Unknown)]
    public async Task A_clear_yes_to_deliberate_and_a_clear_no_to_broken_is_expected(ProblemKind written)
    {
        var model = new FakeChatClient(Say("Yes."), Say("No."));

        var explanation = await new EvidenceChecker(model).CheckKindAsync(AnyGroup, Explained(2) with { Kind = written });

        Assert.Equal(Explained(2) with { Kind = ProblemKind.Expected }, explanation); // nothing else changes
        Assert.Equal(2, model.Calls);
    }

    [Theory]
    [InlineData("Yes.", "Yes.", 2)]
    [InlineData("Yes.", "Perhaps.", 2)]
    [InlineData("No.", "No.", 1)]
    [InlineData("No.", "Yes.", 1)]
    [InlineData("Perhaps.", "No.", 1)]
    [InlineData("", "No.", 1)]
    public async Task Any_other_pair_of_answers_leaves_the_kind_as_written(string deliberate, string broken, int calls)
    {
        var model = new FakeChatClient(Say(deliberate), Say(broken));

        var explanation = await new EvidenceChecker(model).CheckKindAsync(AnyGroup, Explained(2) with { Kind = ProblemKind.HandledFailure });

        Assert.Equal(ProblemKind.HandledFailure, explanation.Kind);
        Assert.Equal(calls, model.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failed_kind_question_leaves_the_kind_as_written(bool firstAnswered)
    {
        // a timeout arrives as a TaskCanceledException while the caller's token is not cancelled
        var timeout = new TaskCanceledException("slow");
        var model = firstAnswered ? new FakeChatClient(Say("Yes."), timeout) : new FakeChatClient(timeout);

        var explanation = await new EvidenceChecker(model).CheckKindAsync(AnyGroup, Explained(2));

        Assert.Equal(ProblemKind.Crash, explanation.Kind);
        Assert.Equal(firstAnswered ? 2 : 1, model.Calls);
    }

    [Fact]
    public async Task A_kind_that_is_already_expected_is_not_asked_about()
    {
        var model = new FakeChatClient();

        var explanation = await new EvidenceChecker(model).CheckKindAsync(AnyGroup, Explained(2) with { Kind = ProblemKind.Expected });

        Assert.Equal(ProblemKind.Expected, explanation.Kind);
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task Cancelling_during_a_kind_question_ends_the_call()
    {
        using var stop = new CancellationTokenSource();
        var model = new FakeChatClient((Func<CancellationToken, Task<ChatResponse>>)(token =>
        {
            stop.Cancel();
            return Task.FromCanceled<ChatResponse>(token);
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new EvidenceChecker(model).CheckKindAsync(AnyGroup, Explained(2), stop.Token));
    }

    [Theory]
    [InlineData(EvidenceChecker.DeliberateQuestion, "No.")]
    [InlineData(EvidenceChecker.BrokenQuestion, "Yes.")]
    public async Task The_mock_model_calls_its_problems_real_failures(string question, string answer)
    {
        var response = await MockExplanationBackend.CreateChatClient().GetResponseAsync($"Message: SmtpException\n\n{question}");

        Assert.Equal(answer, response.Text);
    }
}
