using System.Text.Json;
using LogLens.Core.Logs;
using LogLens.Core.Logs.Formats;

namespace LogLens.Tests.Logs;

/// <summary>The special cases of each reader that the samples do not show.</summary>
public class LogFormatTests
{
    private static readonly LogReader Reader = new();

    private static IReadOnlyList<LogEvent> Read(string format, params string[] lines) =>
        [.. Reader.ReadLines(lines, format).Events];

    [Fact]
    public void ILogger_simple_reads_single_line_mode_and_timestamps()
    {
        var events = Read("ilogger-simple",
            "2026-12-15 16:40:01.123 +01:00 info: App.Orders[0] Order 7 saved",
            "warn: App.Orders[3]",
            "      Order 8 is late");

        Assert.Equal("Order 7 saved", events[0].Message);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 16, 40, 1, 123, TimeSpan.FromHours(1)), events[0].Timestamp);
        Assert.Equal("App.Orders", events[1].Category);
        Assert.Equal(LogSeverity.Warning, events[1].Level);
        Assert.Equal("Order 8 is late", events[1].Message);
    }

    [Fact]
    public void A_time_of_day_without_a_date_is_no_timestamp()
    {
        var events = Read("ilogger-simple", "16:40:01 warn: App.Orders[3] Order 8 is late");

        Assert.Equal("Order 8 is late", events[0].Message);
        Assert.Null(events[0].Timestamp);
        Assert.Null(EventFactory.ParseTimestamp("16:40:01.123"));
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 15, 42, 16, TimeSpan.Zero), EventFactory.ParseTimestamp("2026-12-15T15:42:16Z"));
    }

    [Fact]
    public void ILogger_simple_keeps_multi_line_messages()
    {
        var events = Read("ilogger-simple",
            "info: App.Report[0]",
            "      Line one",
            "      Line two");

        Assert.Equal("Line one\nLine two", Assert.Single(events).Message);
    }

    [Fact]
    public void Systemd_rebuilds_the_exception_lines_from_the_spacing()
    {
        var lines = ILoggerSystemdFormat.Unflatten(
            "Save failed System.InvalidOperationException: Outer  ---> System.TimeoutException: Inner    at App.Inner() --- End of stack trace from previous location ---    at App.Async()    --- End of inner exception stack trace ---    at App.Outer()");

        Assert.Equal(
            [
                "Save failed",
                "System.InvalidOperationException: Outer",
                "---> System.TimeoutException: Inner",
                "at App.Inner()",
                "--- End of stack trace from previous location ---",
                "at App.Async()",
                "--- End of inner exception stack trace ---",
                "at App.Outer()",
            ],
            lines);
    }

    [Fact]
    public void NLog_splits_at_the_bar_before_the_exception_even_when_the_message_has_bars()
    {
        Assert.Equal(["a|b failed", "System.Exception: boom"], NLogFormat.SplitMessageAndException("a|b failed|System.Exception: boom"));
        Assert.Equal(["a|b|c"], NLogFormat.SplitMessageAndException("a|b|c"));
    }

    [Fact]
    public void Compact_json_renders_the_template_and_defaults_to_information()
    {
        var events = Read("serilog-compact-json",
            """{"@t":"2026-12-15T15:00:00Z","@mt":"Order {OrderId} for {@Customer} costs {Total:N2} {{EUR}} {Missing}","OrderId":7,"Customer":{"Name":"Ana"},"Total":12.5}""");

        var single = Assert.Single(events);
        Assert.Equal("Order 7 for {\"Name\":\"Ana\"} costs 12.5 {EUR} {Missing}", single.Message);
        Assert.Equal(LogSeverity.Information, single.Level);
    }

    [Fact]
    public void Compact_json_prefers_a_rendered_message()
    {
        using var document = JsonDocument.Parse("""{"OrderId":7}""");
        Assert.Equal("Order 7", SerilogCompactJsonFormat.Render("Order {OrderId}", document.RootElement));

        var events = Read("serilog-compact-json", """{"@t":"2026-12-15T15:00:00Z","@m":"Already rendered","@mt":"ignored {X}"}""");
        Assert.Equal("Already rendered", Assert.Single(events).Message);
    }

    [Fact]
    public void Fallback_ends_a_frameless_exception_at_the_next_log_line()
    {
        var events = Read("fallback",
            "12:00:01 ERR something broke",
            "System.InvalidOperationException: no frames here",
            "12:00:02 INF next event that must not be swallowed",
            "System.TimeoutException: second",
            "   at App.Run()");

        Assert.Equal(2, events.Count);
        Assert.Equal("no frames here", events[0].Exception!.Message);
        Assert.Equal("12:00:01 ERR something broke", events[0].Message);
        Assert.Equal(LogSeverity.Error, events[0].Level);
        Assert.Equal("System.TimeoutException", events[1].Exception!.Type);
        Assert.Equal("12:00:02 INF next event that must not be swallowed", events[1].Message);
        Assert.Equal(LogSeverity.Information, events[1].Level);
    }

    [Fact]
    public void Fallback_keeps_continuation_lines_that_belong_to_the_exception()
    {
        var events = Read("fallback",
            "System.InvalidOperationException: Outer",
            " ---> System.IO.FileNotFoundException: Could not find file 'a'.",
            "File name: 'a'",
            "   at App.Read()",
            "--- End of stack trace from previous location ---",
            "   at App.Load()",
            "   --- End of inner exception stack trace ---",
            "   at App.Main()");

        var exception = Assert.Single(events).Exception!;
        Assert.Equal("a", exception.Inner!.Data["FileName"]);
        Assert.Equal(2, exception.Inner.Frames.Count);
        Assert.Equal("App.Main", Assert.Single(exception.Frames).Method);
    }

    [Fact]
    public void Fallback_gives_an_exception_right_after_another_no_message_of_its_own()
    {
        var events = Read("fallback",
            "ERROR Saving the order failed",
            "System.InvalidOperationException: First",
            "   at App.Save()",
            "System.ArgumentException: Second",
            "   at App.Load()");

        Assert.Equal(2, events.Count);
        Assert.Equal("ERROR Saving the order failed", events[0].Message);
        Assert.Equal(LogSeverity.Error, events[0].Level);
        Assert.Equal("", events[1].Message);
        Assert.Null(events[1].Level);
    }

    [Fact]
    public void Numbers_too_big_for_an_int_are_left_out_instead_of_failing()
    {
        var events = Read("ilogger-simple",
            "fail: App.Orders[99999999999]",
            "      Saving failed",
            "      System.Exception: boom",
            "         at App.Orders.Save() in Orders.cs:line 99999999999");

        var logEvent = Assert.Single(events);
        Assert.Null(logEvent.EventId);
        Assert.Null(Assert.Single(logEvent.Exception!.Frames).Line);
    }

    [Fact]
    public void Detection_falls_back_when_nothing_matches_and_names_can_be_forced()
    {
        Assert.Equal("fallback", Reader.Detect([]).Name);
        Assert.Equal("fallback", Reader.Detect(["just some text", "more text"]).Name);
        Assert.Equal("nlog", Reader.GetFormat("NLOG").Name);
        Assert.Throws<ArgumentException>(() => Reader.GetFormat("log4net"));
    }

    [Theory]
    [InlineData("fail", LogSeverity.Error)]
    [InlineData("ERR", LogSeverity.Error)]
    [InlineData("ERROR", LogSeverity.Error)]
    [InlineData("crit", LogSeverity.Critical)]
    [InlineData("FTL", LogSeverity.Critical)]
    [InlineData("Fatal", LogSeverity.Critical)]
    [InlineData("VRB", LogSeverity.Trace)]
    [InlineData("information", LogSeverity.Information)]
    public void Level_names_from_every_logger_map_to_one_scale(string name, LogSeverity level) =>
        Assert.Equal(level, LevelNames.Parse(name));

    [Fact]
    public void Unknown_level_names_and_syslog_priorities_map_sensibly()
    {
        Assert.Null(LevelNames.Parse("loud"));
        Assert.Null(LevelNames.Parse(null));
        Assert.Equal(LogSeverity.Error, LevelNames.FromSyslogPriority(3));
        Assert.Equal(LogSeverity.Warning, LevelNames.FromSyslogPriority(4));
        Assert.Equal(LogSeverity.Information, LevelNames.FromSyslogPriority(6));
    }

    [Fact]
    public void A_log_the_app_is_still_writing_can_be_read()
    {
        var path = Path.Combine(Path.GetTempPath(), $"loglens-{Guid.NewGuid():N}.log");
        try
        {
            // Open for writing and shared only for reading, as Serilog's file sink keeps its file.
            using var writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            writer.WriteLine("2026-12-15 16:34:33.934 +01:00 [ERR] Settings could not be loaded");
            writer.Flush();

            var result = Reader.ReadFile(path);

            Assert.Equal("serilog-text", result.Format.Name);
            Assert.Equal("Settings could not be loaded", Assert.Single(result.Events).Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Context_summaries_read_level_category_and_first_message_line()
    {
        var logEvent = new LogEvent(1, null, LogSeverity.Warning, "App.Orders", "Order late\nsecond line", null);

        Assert.Equal("Warning App.Orders: Order late", LogReader.Summarize(logEvent));
        Assert.Equal("Order late", LogReader.Summarize(logEvent with { Level = null, Category = null }));
    }
}
