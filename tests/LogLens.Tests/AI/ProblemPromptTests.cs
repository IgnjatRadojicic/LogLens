using LogLens.AI.Explaining;
using LogLens.Core;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping;
using LogLens.Core.Logs;
using Microsoft.Extensions.AI;

namespace LogLens.Tests.AI;

/// <summary>
/// The prompt for the sample groups (the fake app's run), plus hand-made groups for the size limits.
/// </summary>
public class ProblemPromptTests
{
    private static readonly IReadOnlyList<ErrorGroup> SampleGroups =
        new LogAnalyzer().AnalyzeFile(Samples.Path("serilog-compact.clef")).Grouping.Groups;

    private static string SampleText(string exceptionType) =>
        ProblemPrompt.For(SampleGroups.Single(g => g.Example.Exception?.Type == exceptionType))[1].Text;

    /// <summary>The text's lines without their [n] labels.</summary>
    private static string[] Lines(string text) =>
        [.. text.Split(Environment.NewLine).Select(line => System.Text.RegularExpressions.Regex.Replace(line, @"^\[\d+\] ", ""))];

    [Fact]
    public void The_instructions_ask_for_every_field_and_offer_every_category()
    {
        var instructions = ProblemPrompt.Instructions;

        string[] fields = ["logShows", "likelyCause", "suggestedFix", "evidenceLine", "title", "kind", "category", "severity"];
        Assert.All(fields, field => Assert.Contains($"\"{field}\"", instructions, StringComparison.Ordinal));
        Assert.All(Explanation.Categories, category => Assert.Contains($"\"{category}\"", instructions, StringComparison.Ordinal));
    }

    [Fact]
    public void The_model_gets_the_instructions_then_the_problem()
    {
        var messages = ProblemPrompt.For(SampleGroups[0]);

        Assert.Equal([ChatRole.System, ChatRole.User], messages.Select(m => m.Role));
        Assert.Equal(ProblemPrompt.Instructions, messages[0].Text);
        Assert.StartsWith("[1] Problem group: exception", messages[1].Text, StringComparison.Ordinal);
        Assert.All(Lines(messages[1].Text).Zip(messages[1].Text.Split(Environment.NewLine)), pair =>
            Assert.True(pair.First.Trim().Length == 0 || pair.Second.StartsWith('[') || pair.Second.EndsWith(':'), pair.Second));
        Assert.Contains($"{Environment.NewLine}Exception chain:{Environment.NewLine}", messages[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_group_hit_from_several_methods_lists_them_and_one_from_one_method_does_not()
    {
        var group = SampleGroups.First(g => g.Example.Exception is not null);

        var several = string.Join(Environment.NewLine, Lines(ProblemPrompt.For(group with { Places = ["App.Cache.GetToken", "App.Cache.IsVerified"] })[1].Text));
        var one = ProblemPrompt.For(group with { Places = ["App.Cache.GetToken"] })[1].Text;

        Assert.Contains($"The same failure came from 2 methods of your code:{Environment.NewLine}- App.Cache.GetToken{Environment.NewLine}- App.Cache.IsVerified", several, StringComparison.Ordinal);
        Assert.DoesNotContain("The same failure came from", one, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_sample_group_fits_the_budget_without_cutting()
    {
        foreach (var group in SampleGroups)
        {
            var messages = ProblemPrompt.For(group);

            Assert.True(ProblemPrompt.EstimateTokens(messages[0].Text) + ProblemPrompt.EstimateTokens(messages[1].Text) <= ProblemPrompt.PromptTokenBudget);
            Assert.DoesNotContain("(cut to fit)", messages[1].Text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void An_exception_group_shows_the_chain_the_facts_and_only_the_apps_frames()
    {
        var text = SampleText("Microsoft.EntityFrameworkCore.DbUpdateException");
        var lines = Lines(text);

        Assert.Contains("Exception chain:", lines);
        Assert.Contains(lines, l => l.StartsWith("  -> Npgsql.PostgresException: 23505: duplicate key value", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("- PostgreSQL error 23505 (unique_violation", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.StartsWith("- Microsoft.EntityFrameworkCore.DbUpdateException: The real cause", StringComparison.Ordinal));

        var frames = lines.Where(l => l.StartsWith("  at ", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(frames);
        Assert.All(frames, frame => Assert.StartsWith("  at SampleApp.", frame, StringComparison.Ordinal));
        Assert.Equal("  at SampleApp.Users.UserRepository.ExecuteInsert(String email) in Users.cs:line 22", frames[0]);
    }

    [Fact]
    public void Exception_data_already_in_the_message_is_left_out()
    {
        var lines = Lines(SampleText("Microsoft.EntityFrameworkCore.DbUpdateException"));

        Assert.Contains("     data: Severity=ERROR, SchemaName=public", lines);
    }

    [Fact]
    public void A_message_that_reads_like_its_pattern_is_not_repeated()
    {
        var lines = Lines(SampleText("System.InvalidOperationException"));

        Assert.Contains("- Settings could not be loaded, falling back to defaults", lines);
        Assert.DoesNotContain("Message:", lines);
    }

    [Fact]
    public void An_aggregate_exception_shows_its_other_inner_exceptions()
    {
        var lines = Lines(SampleText("System.AggregateException"));

        Assert.Contains("     also inside: System.IO.InvalidDataException: Refund row 17 has an unknown currency 'XYZ'.", lines);
        Assert.Contains("  -> System.TimeoutException: The operation has timed out while reading sales from the warehouse API.", lines);
    }

    [Fact]
    public void A_group_without_an_exception_shows_its_message_and_what_came_before()
    {
        var text = ProblemPrompt.For(SampleGroups.Single(g => g.Example.Exception is null))[1].Text;
        var lines = Lines(text);

        Assert.Equal("Problem group: logged message, no exception", lines[0]);
        Assert.Contains("Level: Warning (highest seen)", lines);
        Assert.Contains("Logged just before the first one, mentioning 1042:", lines);
        Assert.DoesNotContain("Exception chain:", lines);
    }

    [Fact]
    public void Only_lines_that_share_a_value_with_the_failure_are_shown_as_what_came_before()
    {
        // In the sample, requests for orders 1077 and 1093 run between the checkout of order 1043 and its failure.
        var payment = Lines(SampleText("System.Net.Http.HttpRequestException"));
        var nullReference = Lines(SampleText("System.NullReferenceException"));

        Assert.Contains("Logged just before the first one, mentioning 1043:", payment);
        Assert.All(Context(payment), line => Assert.Contains("1043", line, StringComparison.Ordinal));
        Assert.Contains(Context(payment), line => line.EndsWith("POST /api/checkout/1043", StringComparison.Ordinal));
        Assert.Contains(Context(nullReference), line => line.EndsWith("Customer lookup returned no rows for order 1042", StringComparison.Ordinal));
        Assert.All(Context(nullReference), line => Assert.Contains("1042", line, StringComparison.Ordinal));
    }

    [Fact]
    public void Without_a_shared_value_the_section_about_what_came_before_is_left_out()
    {
        string[] context = ["Information Shop.Api.Orders: Order 1093 loaded"];
        var unrelated = Group(Exception("System.InvalidOperationException", "Order 1043 could not be saved", []), context);
        var withoutValues = Group(Exception("System.InvalidOperationException", "Saving failed", []), context);

        Assert.DoesNotContain("Logged just before", ProblemPrompt.Describe(unrelated, 500), StringComparison.Ordinal);
        Assert.DoesNotContain("Logged just before", ProblemPrompt.Describe(withoutValues, 500), StringComparison.Ordinal);
        Assert.DoesNotContain("Order 1093", ProblemPrompt.Describe(withoutValues, 500), StringComparison.Ordinal);
    }

    /// <summary>The lines under "Logged just before", the last part of the text.</summary>
    private static List<string> Context(string[] lines)
    {
        var start = Array.FindIndex(lines, line => line.StartsWith("Logged just before", StringComparison.Ordinal));
        return start < 0 ? [] : [.. lines.Skip(start + 1).TakeWhile(line => line.StartsWith("- ", StringComparison.Ordinal))];
    }

    [Fact]
    public void A_log_without_levels_says_so()
    {
        var group = new LogAnalyzer().AnalyzeFile(Samples.Path("plain-exception.txt")).Grouping.Groups[0];

        Assert.Contains("Level: not written by this log format", Lines(ProblemPrompt.For(group)[1].Text));
    }

    [Fact]
    public void Without_frames_from_the_app_the_top_library_frames_are_shown()
    {
        var exception = Exception("System.Net.Sockets.SocketException", "Connection refused",
            [new FrameInfo("System.Net.Sockets.Socket.Connect", "EndPoint remoteEP", null, null, IsInApp: false)]);

        var lines = Lines(ProblemPrompt.Describe(Group(exception), 500));

        Assert.Contains("Top frames (none are from your app's code):", lines);
        Assert.Contains("  at System.Net.Sockets.Socket.Connect(EndPoint remoteEP)", lines);
    }

    [Fact]
    public void A_big_group_loses_context_and_frames_first_and_keeps_its_facts()
    {
        var frames = Enumerable.Range(1, 8)
            .Select(i => new FrameInfo($"Shop.Api.Step{i}.Run", "", $"/src/Step{i}.cs", 10 + i, IsInApp: true)).ToList();
        var context = Enumerable.Range(1, 5).Select(i => $"Information Shop.Api: step {i} for order 1042 {new string('x', 250)}").ToList();
        var group = Group(Exception("System.InvalidOperationException", "Order 1042 " + new string('m', 900), frames), context, facts: ["The fact that matters."]);

        var generous = ProblemPrompt.Describe(group, 5000);
        var tight = ProblemPrompt.Describe(group, 200);

        Assert.Equal(5, Lines(generous).Count(l => l.StartsWith("- Information", StringComparison.Ordinal)));
        Assert.Equal(5, Lines(generous).Count(l => l.StartsWith("  at ", StringComparison.Ordinal)));
        Assert.True(ProblemPrompt.EstimateTokens(tight) <= 200);
        Assert.DoesNotContain("Logged just before", tight, StringComparison.Ordinal);
        Assert.InRange(Lines(tight).Count(l => l.StartsWith("  at ", StringComparison.Ordinal)), 1, 2);
        Assert.Contains("- The fact that matters.", Lines(tight));
        Assert.DoesNotContain("(cut to fit)", tight, StringComparison.Ordinal);
    }

    [Fact]
    public void A_deep_exception_chain_loses_its_middle_and_keeps_the_facts()
    {
        ExceptionInfo? chain = null;
        for (var level = 12; level >= 1; level--)
        {
            chain = new ExceptionInfo($"Shop.Level{level}Exception", $"Level {level} failed: {new string('m', 150)}", [], chain, [], new Dictionary<string, string>());
        }

        var lines = Lines(ProblemPrompt.Describe(Group(chain!, facts: ["The fact that matters."]), 200));

        Assert.True(ProblemPrompt.EstimateTokens(string.Join(Environment.NewLine, lines)) <= 200);
        Assert.Contains("- The fact that matters.", lines);
        Assert.Contains(lines, line => line.StartsWith("  Shop.Level1Exception: Level 1 failed", StringComparison.Ordinal));
        Assert.Contains("  -> … 10 more exceptions in between", lines);
        Assert.Contains(lines, line => line.StartsWith("  -> Shop.Level12Exception: Level 12 failed", StringComparison.Ordinal));
        Assert.DoesNotContain("(cut to fit)", lines);
    }

    [Fact]
    public void A_group_too_big_for_the_smallest_limits_is_cut_at_the_end()
    {
        var facts = Enumerable.Range(1, 20).Select(i => $"Fact {i}: {new string('f', 100)}").ToList();
        var group = Group(Exception("System.Exception", "boom", []), facts: facts);

        var text = ProblemPrompt.Describe(group, 200);

        Assert.True(ProblemPrompt.EstimateTokens(text) <= 200);
        Assert.StartsWith("Problem group: exception", text, StringComparison.Ordinal);
        Assert.EndsWith("(cut to fit)", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a\r\n\r\n   b\tc ", 100, "a b c")]
    [InlineData("abcdefghij", 10, "abcdefghij")]
    [InlineData("abcdefghij", 5, "abcd…")]
    [InlineData("abc defghij", 5, "abc…")]
    public void Cut_makes_one_line_of_at_most_the_given_length(string text, int max, string expected) =>
        Assert.Equal(expected, ProblemPrompt.Cut(text, max));

    [Fact]
    public void Cut_does_not_split_an_emoji() =>
        Assert.Equal("ab…", ProblemPrompt.Cut("ab\U0001F600cd", 4));

    [Theory]
    [InlineData("User 3f2a9c1e-0b7d-4c55-9e1a-2b3c4d5e6f70 failed", "User 3f2a9c1e… failed")]
    [InlineData("trace 4bf92f3577b34da6a3ce929d0e0e4736 ended", "trace 4bf92f35… ended")]
    [InlineData(
        "Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxMjM0NTY3ODkwIiwibmFtZSI6IkpvaG4gRG9lIn0.abc rejected",
        "Bearer eyJhbGci….eyJzdWIi….abc rejected")]
    [InlineData("IX_Users_TenantId_NormalizedEmail2 and HttpRequestExceptionWasThrownByTheClient", "IX_Users_TenantId_NormalizedEmail2 and HttpRequestExceptionWasThrownByTheClient")]
    [InlineData("order 1043, HRESULT 0x80004005", "order 1043, HRESULT 0x80004005")]
    [InlineData("/home/app/src/Services2026/PaymentCaptureService.cs", "/home/app/src/Services2026/PaymentCaptureService.cs")]
    public void Long_ids_are_shortened_and_names_stay(string text, string expected) =>
        Assert.Equal(expected, ProblemPrompt.ShortenIds(text));

    [Fact]
    public void A_budget_too_small_for_any_description_is_a_programming_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ProblemPrompt.Describe(SampleGroups[0], 10));

    private static ExceptionInfo Exception(string type, string message, IReadOnlyList<FrameInfo> frames) =>
        new(type, message, frames, Inner: null, AggregateInners: [], Data: new Dictionary<string, string>());

    private static ErrorGroup Group(ExceptionInfo exception, IReadOnlyList<string>? context = null, IReadOnlyList<string>? facts = null)
    {
        var example = new LogEvent(1, null, LogSeverity.Error, "Shop.Api.Handler", "Request failed", exception)
        {
            ContextBefore = context ?? [],
        };
        return new ErrorGroup(
            new Fingerprint(FingerprintKind.Exception, "test"), example, Count: 1, LogSeverity.Error, FirstSeen: null, LastSeen: null,
            FirstLine: 1, LastLine: 1, Categories: ["Shop.Api.Handler"], Messages: ["Request failed"], Facts: facts ?? [], Hints: [],
            DuplicatesSkipped: 0);
    }
}
