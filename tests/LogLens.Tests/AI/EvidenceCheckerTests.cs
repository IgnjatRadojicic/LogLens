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
        Logged just before:
        - Information Shop.Api.TaskService: User 9b2259f7… creating task
        """);

    private const string RealQuote = "StackExchange.Redis.RedisConnectionException: It was not possible to connect to the redis server(s) localhost:6379/Interactive.";

    private static readonly ErrorGroup AnyGroup =
        new LogAnalyzer().AnalyzeFile(Samples.Path("serilog-compact.clef")).Grouping.Groups[0];

    private static Explanation Explained(int line, Evidence? evidence = null) =>
        new("Redis down", ProblemKind.Crash, "infrastructure", ProblemSeverity.High, "W", "Redis is not running on localhost:6379.", "S", line)
        {
            Evidence = evidence,
        };

    private static ChatResponse Say(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static ChatResponse Cause(string cause) => Say($$"""{"whatHappened": "W", "likelyCause": "{{cause}}"}""");

    [Fact]
    public void Content_lines_are_labelled_and_found_by_their_number_and_headers_are_not()
    {
        Assert.StartsWith("[1] Problem group: exception", Input, StringComparison.Ordinal);
        Assert.Equal(RealQuote, ProblemPrompt.LabelledLine(Input, 2));
        Assert.Contains("\nException chain:\n", Input.ReplaceLineEndings("\n"), StringComparison.Ordinal); // headers get no label
        Assert.Null(ProblemPrompt.LabelledLine(Input, 9));
    }

    [Fact]
    public async Task The_pointed_at_line_is_copied_and_yes_then_no_is_high()
    {
        var model = new FakeChatClient(Say("Yes."), Say("No."));

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(2));

        Assert.Equal((EvidenceLevel.High, RealQuote), (explanation.Evidence?.Level, explanation.EvidenceQuote));
        Assert.Equal(2, model.Calls);
    }

    [Theory]
    [InlineData(0, "the log does not state the cause")]
    [InlineData(9, "the model pointed at line 9, which does not exist")]
    public async Task No_line_or_a_missing_line_is_medium_without_asking(int line, string reason)
    {
        var model = new FakeChatClient();

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(line));

        Assert.Equal((new Evidence(EvidenceLevel.Medium, reason), ""), (explanation.Evidence, explanation.EvidenceQuote));
        Assert.Equal(0, model.Calls);
    }

    [Fact]
    public async Task No_to_the_question_is_medium_without_asking_the_opposite()
    {
        var model = new FakeChatClient(Say("No."));

        var explanation = await new EvidenceChecker(model).CheckAsync(Input, Explained(2));

        Assert.Equal(EvidenceLevel.Medium, explanation.Evidence?.Level);
        Assert.Equal(1, model.Calls);
    }

    [Theory]
    [InlineData("Yes.")]
    [InlineData("The line suggests it.")]
    public async Task Yes_to_both_ways_or_no_clear_answer_is_medium(string opposite)
    {
        var explanation = await new EvidenceChecker(new FakeChatClient(Say("Yes"), Say(opposite))).CheckAsync(Input, Explained(2));

        Assert.Equal(EvidenceLevel.Medium, explanation.Evidence?.Level);
    }

    [Fact]
    public async Task A_failed_check_is_medium_and_says_so()
    {
        var explanation = await new EvidenceChecker(new FakeChatClient(new TimeoutException("slow"))).CheckAsync(Input, Explained(2));

        Assert.Equal(new Evidence(EvidenceLevel.Medium, "the check could not run"), explanation.Evidence);
    }

    [Fact]
    public async Task When_every_sample_agrees_the_level_stays()
    {
        var model = new FakeChatClient(
            Cause("Redis is down"), Cause("The Redis server is not running"), Cause("Nothing listens on localhost:6379"),
            Say("Yes"), Say("No"), Say("Yes"), Say("No"), Say("Yes"), Say("No"));

        var evidence = await new EvidenceChecker(model).DoubleCheckAsync(AnyGroup, Explained(2, new(EvidenceLevel.High, "the log states the cause")));

        Assert.Equal((EvidenceLevel.High, true, null), (evidence.Level, evidence.DoubleChecked, evidence.AlternativeCause));
        Assert.Equal(9, model.Calls);
    }

    [Fact]
    public async Task When_one_sample_agrees_the_level_drops_and_the_majority_cause_is_shown()
    {
        var model = new FakeChatClient(
            Cause("A firewall blocks the port"), Cause("Redis is down"), Cause("The firewall drops the connection"),
            Say("No"),                         // sample 1 vs shown: new group
            Say("Yes"), Say("No"),             // sample 2 vs shown: joins it
            Say("No"), Say("Yes"), Say("No")); // sample 3 vs shown, then vs sample 1: joins sample 1

        var evidence = await new EvidenceChecker(model).DoubleCheckAsync(AnyGroup, Explained(2, new(EvidenceLevel.High, "the log states the cause")));

        Assert.Equal(EvidenceLevel.Medium, evidence.Level);
        Assert.Equal("1 of 3 samples agree with this cause", evidence.Reason);
        Assert.Equal("A firewall blocks the port", evidence.AlternativeCause);
    }

    [Fact]
    public async Task When_no_sample_agrees_the_level_is_low()
    {
        var model = new FakeChatClient(
            Cause("A deadlock"), Cause("The isolation level"), Cause("A subscription state"),
            Say("No"), Say("No"), Say("No"), Say("No"), Say("No"), Say("No"));

        var evidence = await new EvidenceChecker(model).DoubleCheckAsync(AnyGroup, Explained(0, new(EvidenceLevel.Medium, "the log does not state the cause")));

        Assert.Equal((EvidenceLevel.Low, null), (evidence.Level, evidence.AlternativeCause));
    }

    [Fact]
    public async Task Too_few_readable_samples_keep_the_level()
    {
        var model = new FakeChatClient(Say("Sorry."), Say("{\"whatHappened\": \"W\"}"), Cause("Redis is down"));

        var evidence = await new EvidenceChecker(model).DoubleCheckAsync(AnyGroup, Explained(2, new(EvidenceLevel.High, "the log states the cause")));

        Assert.Equal((EvidenceLevel.High, true), (evidence.Level, evidence.DoubleChecked));
        Assert.EndsWith("double-check incomplete", evidence.Reason, StringComparison.Ordinal);
    }
}
