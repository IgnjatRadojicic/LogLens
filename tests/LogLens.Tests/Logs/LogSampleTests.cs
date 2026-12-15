using LogLens.Core.Logs;
using LogLens.Tests.Exceptions;

namespace LogLens.Tests.Logs;

/// <summary>
/// Every sample file holds the same 36-event scenario written by a different logger, so each must read back to the
/// counts in tests/samples/expected.json, and all must agree with each other.
/// </summary>
public class LogSampleTests
{
    private static readonly LogReader Reader = new();

    /// <summary>Sample file and the format detection should pick.</summary>
    public static TheoryData<string, string> Files => new()
    {
        { "ilogger-simple.log", "ilogger-simple" },
        { "ilogger-simple-timestamps.log", "ilogger-simple" },
        { "ilogger-json.log", "ilogger-json" },
        { "ilogger-systemd.log", "ilogger-systemd" },
        { "serilog.log", "serilog-text" },
        { "serilog-console.log", "serilog-console" },
        { "serilog-compact.clef", "serilog-compact-json" },
        { "nlog.log", "nlog" },
        { "serilog-custom.log", "fallback" },
    };

    public static TheoryData<string> AllFiles => [.. Files.Select(row => (string)row[0])];

    public static TheoryData<string> KnownFormatFiles =>
        [.. Files.Select(row => (string)row[0]).Where(file => file != "serilog-custom.log")];

    private static IReadOnlyList<LogEvent> Read(string file) => [.. Reader.ReadFile(Samples.Path(file)).Events];

    [Theory]
    [MemberData(nameof(Files))]
    public void Format_is_detected(string file, string format) =>
        Assert.Equal(format, Reader.ReadFile(Samples.Path(file)).Format.Name);

    [Theory]
    [MemberData(nameof(KnownFormatFiles))]
    public void Every_event_is_read_with_its_level(string file)
    {
        var events = Read(file);

        Assert.Equal(Samples.Expected.Events, events.Count);
        Assert.Equal(Samples.Expected.EventsWithException, events.Count(e => e.Exception is not null));
        Assert.Equal(
            Samples.Expected.ByLevel.OrderBy(p => p.Key),
            events.GroupBy(e => e.Level.ToString()!).Select(g => KeyValuePair.Create(g.Key, g.Count())).OrderBy(p => p.Key));
    }

    [Theory]
    [MemberData(nameof(AllFiles))]
    public void Every_exception_is_found_with_its_type(string file)
    {
        var exceptions = Read(file).Select(e => e.Exception).OfType<Core.Exceptions.ExceptionInfo>().ToList();

        Assert.Equal(
            Samples.Expected.ByExceptionType.OrderBy(p => p.Key),
            exceptions.GroupBy(e => e.Type).Select(g => KeyValuePair.Create(g.Key, g.Count())).OrderBy(p => p.Key));
    }

    [Theory]
    [MemberData(nameof(AllFiles))]
    public void Every_exception_has_the_shape_of_the_real_one(string file)
    {
        foreach (var logEvent in Read(file).Where(e => e.Exception is not null))
        {
            var truth = Samples.ExceptionFixtures.Single(f => f.Exception.Type == logEvent.Exception!.Type).Exception;

            // NLog flattens an AggregateException before writing it (AggregateException.Flatten). The flattened copy
            // was never thrown, so the log has no frames for it: only its inner exceptions keep theirs.
            if (file == "nlog.log" && truth.Type == "System.AggregateException")
            {
                truth = truth with { FrameCount = 0, FirstFrame = null };
            }

            ExceptionShape.AssertSameShape(truth, logEvent.Exception!, $"{file} line {logEvent.LineNumber}");
        }
    }

    [Theory]
    [MemberData(nameof(KnownFormatFiles))]
    public void Messages_are_the_same_in_every_format(string file)
    {
        var reference = Read("ilogger-simple.log").Select(e => e.Message);

        // Serilog's text output quotes non-string values such as a TimeSpan ("00:00:31"); the other loggers do not.
        var messages = Read(file).Select(e => file is "serilog.log" or "serilog-console.log"
            ? System.Text.RegularExpressions.Regex.Replace(e.Message, "\"(\\d{2}:\\d{2}:\\d{2})\"", "$1")
            : e.Message);

        Assert.Equal(reference, messages);
    }

    [Theory]
    [InlineData("ilogger-simple.log", false)]
    [InlineData("ilogger-simple-timestamps.log", true)]
    [InlineData("ilogger-json.log", false)]
    [InlineData("ilogger-systemd.log", false)]
    [InlineData("serilog.log", true)]
    [InlineData("serilog-console.log", false)] // time of day only, no date
    [InlineData("serilog-compact.clef", true)]
    [InlineData("nlog.log", true)]
    public void Timestamps_are_read_when_the_format_has_them(string file, bool hasTimestamps)
    {
        var events = Read(file);

        Assert.All(events, e => Assert.Equal(hasTimestamps, e.Timestamp is not null));
        if (hasTimestamps)
        {
            Assert.True(events.Zip(events.Skip(1)).All(pair => pair.First.Timestamp <= pair.Second.Timestamp), "timestamps go backwards");
        }
    }

    [Theory]
    [InlineData("ilogger-simple.log", "SampleApp.Configuration.SettingsLoader")]
    [InlineData("ilogger-json.log", "SampleApp.Configuration.SettingsLoader")]
    [InlineData("ilogger-systemd.log", "SampleApp.Configuration.SettingsLoader")]
    [InlineData("serilog.log", null)]
    [InlineData("serilog-console.log", null)]
    [InlineData("serilog-compact.clef", "SampleApp.Configuration.SettingsLoader")]
    [InlineData("nlog.log", "SampleApp.Configuration.SettingsLoader")]
    public void Category_is_read_when_the_format_has_one(string file, string? category) =>
        Assert.Equal(category, Read(file).First(e => e.Exception is not null).Category);

    [Theory]
    [MemberData(nameof(AllFiles))]
    public void Exceptions_carry_the_events_before_them(string file)
    {
        var firstNullReference = Read(file).First(e => e.Exception?.Type == "System.NullReferenceException");

        Assert.Contains(firstNullReference.ContextBefore, line => line.EndsWith("Customer lookup returned no rows for order 1042", StringComparison.Ordinal));
        Assert.True(firstNullReference.ContextBefore.Count <= LogReader.ContextSize);
    }

    [Fact]
    public void Fallback_guesses_levels_and_uses_the_line_before_as_message()
    {
        var events = Read("serilog-custom.log");

        Assert.Equal(11, events.Count(e => e.Level == LogSeverity.Error));
        // 5 Hangfire retries with an exception, and 4 "Customer lookup returned no rows" lines without one.
        Assert.Equal(9, events.Count(e => e.Level == LogSeverity.Warning));
        Assert.Equal(4, events.Count(e => e.Exception is null));
        Assert.DoesNotContain(events, e => e.Level < LogSeverity.Warning);
        // The sample's time of day changes with every SampleGen run, so only the part after it is compared.
        Assert.Matches(@"^\d{2}:\d{2}:\d{2} ", events[0].Message);
        Assert.EndsWith(
            " Error | SampleApp.Configuration.SettingsLoader | Settings could not be loaded, falling back to defaults",
            events[0].Message);
    }

    [Fact]
    public void A_pasted_exception_reads_as_one_event()
    {
        var result = Reader.ReadFile(Samples.Path("plain-exception.txt"));

        Assert.Equal("fallback", result.Format.Name);
        var single = Assert.Single(result.Events);
        Assert.Equal("System.Net.Http.HttpRequestException", single.Exception!.Type);
    }
}
