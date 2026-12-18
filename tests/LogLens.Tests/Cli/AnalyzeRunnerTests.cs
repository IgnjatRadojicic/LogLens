using System.Text.Json;
using LogLens.Cli.Analysis;
using LogLens.Cli.Output;

namespace LogLens.Tests.Cli;

public class AnalyzeRunnerTests
{
    private static readonly string Log = Samples.Path("serilog.log");

    [Fact]
    public async Task Explains_the_top_groups_and_reports_problems_found()
    {
        var client = new FakeChatClient(CliFakes.Answer(CliFakes.Good), CliFakes.Answer("No."), CliFakes.Answer(CliFakes.Good), CliFakes.Answer("No.")); // each answer, then its kind question
        var host = new FakeModelHost(client);
        var (console, output) = CliFakes.Console();

        var report = await new AnalyzeRunner(host, new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { Top = 2 }, CancellationToken.None);

        Assert.Equal(7, report.Groups.Count);
        Assert.Equal([1, 2], report.Selected.Select(g => g.Number));
        Assert.Equal(2, report.ExplainedCount);
        Assert.Equal(ExitCodes.ProblemsFound, report.ExitCode);
        Assert.True(host.Disposed);

        var text = output.ToString();
        Assert.Contains("#1  Duplicate email on registration", text);
        Assert.Contains("Model: fake-model on GPU (Fake)", text);
        Assert.Contains("Done: 2 of 2 explained", text);
        Assert.Contains("5 more not explained", text);
    }

    [Fact]
    public async Task No_ai_never_starts_the_model()
    {
        var host = new FakeModelHost(new FakeChatClient());
        var (console, output) = CliFakes.Console();

        var report = await new AnalyzeRunner(host, new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { UseModel = false }, CancellationToken.None);

        Assert.Equal(0, host.Starts);
        Assert.Empty(report.Selected);
        Assert.Equal(ExitCodes.ProblemsFound, report.ExitCode);
        Assert.Contains("Run without --no-ai", output.ToString());
    }

    [Fact]
    public async Task A_log_without_problems_exits_clean_without_starting_the_model()
    {
        var host = new FakeModelHost(new FakeChatClient());
        var (console, output) = CliFakes.Console();
        var stdin = new StringReader("2026-12-15 16:42:16.000 +00:00 [INF] Started\n2026-12-15 16:42:17.000 +00:00 [INF] Stopped\n");

        var report = await new AnalyzeRunner(host, new ConsoleView(console), stdin)
            .RunAsync(CliFakes.Request(LogSource.StdinArgument), CancellationToken.None);

        Assert.Equal(0, host.Starts);
        Assert.Equal(ExitCodes.Clean, report.ExitCode);
        Assert.Contains("No problems found.", output.ToString());
    }

    [Fact]
    public async Task Standard_input_is_read_like_a_file()
    {
        var (console, _) = CliFakes.Console();
        var request = CliFakes.Request(LogSource.StdinArgument) with { UseModel = false };

        var report = await new AnalyzeRunner(new FakeModelHost(null), new ConsoleView(console), new StringReader(File.ReadAllText(Log)))
            .RunAsync(request, CancellationToken.None);

        Assert.Equal("stdin", report.Files[0].Source.Name);
        Assert.Equal(7, report.Groups.Count);
    }

    [Fact]
    public async Task An_unreadable_answer_shows_the_facts_and_does_not_fail_the_run()
    {
        var client = new FakeChatClient(CliFakes.Answer("not json"), CliFakes.Answer("still not json"));
        var (console, output) = CliFakes.Console();

        var report = await new AnalyzeRunner(new FakeModelHost(client), new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { GroupSelector = "2" }, CancellationToken.None);

        Assert.False(report.Results[2].Succeeded);
        Assert.Equal(ExitCodes.ProblemsFound, report.ExitCode);
        Assert.Contains("#2  NullReferenceException", output.ToString());
        Assert.Contains("could not be read", output.ToString());
    }

    [Fact]
    public async Task A_model_that_does_not_start_leaves_the_facts_and_exit_code_2()
    {
        var host = new FakeModelHost(null, failure: "No variant of 'phi-4-mini' could be loaded.");
        var (console, output) = CliFakes.Console();

        var report = await new AnalyzeRunner(host, new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { Top = 2 }, CancellationToken.None);

        Assert.Equal(ExitCodes.Failure, report.ExitCode);
        Assert.Equal("No variant of 'phi-4-mini' could be loaded.", report.ModelError);
        var text = output.ToString();
        Assert.Contains("Model unavailable", text);
        Assert.Contains("loglens doctor", text);
        Assert.Contains("#1  SmtpException", text);
        Assert.Contains("#2  NullReferenceException", text);
    }

    [Fact]
    public async Task A_model_that_stops_answering_ends_the_explaining()
    {
        var client = new FakeChatClient(CliFakes.Answer(CliFakes.Good), CliFakes.Answer("No."), new HttpRequestException("Connection refused"));
        var host = new FakeModelHost(client);
        var (console, _) = CliFakes.Console();

        var report = await new AnalyzeRunner(host, new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { Top = 3 }, CancellationToken.None);

        Assert.Equal(3, client.Calls); // group 1 and its kind question, group 2; group 3 was not tried
        Assert.Equal(1, report.ExplainedCount);
        Assert.Contains("group 2", report.ModelError);
        Assert.Equal(ExitCodes.Failure, report.ExitCode);
        Assert.True(host.Disposed);
    }

    [Fact]
    public async Task Ctrl_c_keeps_what_is_done_and_stops_the_model()
    {
        using var stop = new CancellationTokenSource();
        var client = new FakeChatClient(
            CliFakes.Answer(CliFakes.Good),
            CliFakes.Answer("No."),
            (Func<CancellationToken, Task<Microsoft.Extensions.AI.ChatResponse>>)(token =>
            {
                stop.Cancel();
                return Task.FromCanceled<Microsoft.Extensions.AI.ChatResponse>(token);
            }));
        var host = new FakeModelHost(client);
        var (console, output) = CliFakes.Console();

        var report = await new AnalyzeRunner(host, new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { Top = 3 }, stop.Token);

        Assert.True(report.Cancelled);
        Assert.Equal(1, report.ExplainedCount);
        Assert.Equal(ExitCodes.Failure, report.ExitCode);
        Assert.True(host.Disposed);
        Assert.Contains("Stopped by Ctrl+C: 1 of 3 explained", output.ToString());
    }

    [Fact]
    public async Task Ctrl_c_while_the_model_starts_stops_without_the_note_about_a_running_answer()
    {
        using var stop = new CancellationTokenSource();
        var (console, output) = CliFakes.Console();

        var report = await new AnalyzeRunner(new CancelledWhileStartingHost(stop), new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { Top = 2 }, stop.Token);

        Assert.True(report.Cancelled);
        Assert.Equal(ExitCodes.Failure, report.ExitCode);
        Assert.Contains("Stopped by Ctrl+C: 0 of 2 explained", output.ToString());
        Assert.DoesNotContain("frees the model's memory", output.ToString());
    }

    /// <summary>Ctrl+C comes while the model loads; the load finishes its step, then gives up.</summary>
    private sealed class CancelledWhileStartingHost(CancellationTokenSource stop) : IModelHost
    {
        public Task<IModelSession> StartAsync(IProgress<LogLens.AI.Foundry.BackendProgress> progress, CancellationToken cancellationToken)
        {
            progress.Report(new LogLens.AI.Foundry.BackendProgress("Loading fake", null));
            stop.Cancel();
            progress.Report(new LogLens.AI.Foundry.BackendProgress("Asking fake a test question", null));
            return Task.FromCanceled<IModelSession>(cancellationToken);
        }
    }

    [Theory]
    [InlineData("99")]
    [InlineData("zzzz")]
    public async Task An_unknown_group_is_an_error(string selector)
    {
        var (console, _) = CliFakes.Console();
        var request = CliFakes.Request(Log) with { GroupSelector = selector, UseModel = false };

        var error = await Assert.ThrowsAsync<CliException>(() =>
            new AnalyzeRunner(new FakeModelHost(null), new ConsoleView(console), TextReader.Null).RunAsync(request, CancellationToken.None));

        Assert.Contains("1 to 7", error.Message);
    }

    [Fact]
    public async Task A_group_can_be_chosen_by_the_start_of_its_id()
    {
        var (console, _) = CliFakes.Console();
        var runner = new AnalyzeRunner(new FakeModelHost(new FakeChatClient(CliFakes.Answer(CliFakes.Good), CliFakes.Answer("No."))), new ConsoleView(console), TextReader.Null);
        var all = await new AnalyzeRunner(new FakeModelHost(null), new ConsoleView(console), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { UseModel = false }, CancellationToken.None);
        var id = all.Groups[3].Group.Fingerprint.Id[..6];

        var report = await runner.RunAsync(CliFakes.Request(Log) with { GroupSelector = id }, CancellationToken.None);

        Assert.Equal(4, Assert.Single(report.Selected).Number);
    }

    [Fact]
    public async Task An_unknown_format_is_an_error()
    {
        var (console, _) = CliFakes.Console();
        var request = CliFakes.Request(Log) with { FormatName = "nope", UseModel = false };

        var error = await Assert.ThrowsAsync<CliException>(() =>
            new AnalyzeRunner(new FakeModelHost(null), new ConsoleView(console), TextReader.Null).RunAsync(request, CancellationToken.None));

        Assert.Contains("nope", error.Message);
    }

    [Fact]
    public async Task Json_writes_one_document_with_every_group_and_its_status()
    {
        var (stderr, _) = CliFakes.Console();
        var stdout = new StringWriter();
        var client = new FakeChatClient(CliFakes.Answer(CliFakes.Good), CliFakes.Answer("No."), CliFakes.Answer("no"), CliFakes.Answer("no"));

        await new AnalyzeRunner(new FakeModelHost(client), new JsonView(stderr, stdout), TextReader.Null)
            .RunAsync(CliFakes.Request(Log) with { Top = 2 }, CancellationToken.None);

        using var document = JsonDocument.Parse(stdout.ToString());
        var root = document.RootElement;
        Assert.Equal(JsonReport.CurrentVersion, root.GetProperty("version").GetInt32());
        Assert.Equal(1, root.GetProperty("summary").GetProperty("exitCode").GetInt32());
        Assert.Equal("fake-model on GPU (Fake)", root.GetProperty("model").GetString());

        var groups = root.GetProperty("groups").EnumerateArray().ToList();
        Assert.Equal(7, groups.Count);
        Assert.Equal("explained", groups[0].GetProperty("status").GetString());
        Assert.Equal("crash", groups[0].GetProperty("explanation").GetProperty("kind").GetString());
        Assert.Equal("unreadable", groups[1].GetProperty("status").GetString());
        Assert.Equal("not-selected", groups[2].GetProperty("status").GetString());
        Assert.Equal("error", groups[0].GetProperty("level").GetString());
        Assert.Equal("serilog.log", Path.GetFileName(groups[0].GetProperty("sources")[0].GetProperty("file").GetString()));
    }
}
