using LogLens.Core;
using LogLens.Core.Grouping;

namespace LogLens.Tests.Grouping;

/// <summary>
/// Every sample holds the same run of the fake app, so every format must group into the same problems: the six
/// exception problems of <c>Scenario.DistinctProblems</c>, plus the "Customer lookup returned no rows" warning
/// (logged without an exception, the Result-pattern case). The fallback reader only finds exceptions.
/// </summary>
public class GroupingSampleTests
{
    private static readonly string[] KnownFormats =
    [
        "ilogger-simple.log", "ilogger-simple-timestamps.log", "ilogger-json.log", "ilogger-systemd.log",
        "serilog.log", "serilog-console.log", "serilog-compact.clef", "nlog.log",
    ];

    public static TheoryData<string> KnownFormatFiles => [.. KnownFormats];

    public static TheoryData<string> FilesWithAllExceptions => [.. KnownFormats, "serilog-custom.log"];

    private const string NoException = "(no exception)";

    private static readonly Dictionary<string, int> ExceptionProblems = new()
    {
        ["System.Net.Mail.SmtpException"] = 6,
        ["System.NullReferenceException"] = 4,
        ["System.Net.Http.HttpRequestException"] = 2,
        ["Microsoft.EntityFrameworkCore.DbUpdateException"] = 2,
        ["System.InvalidOperationException"] = 1,
        ["System.AggregateException"] = 1,
    };

    private static LogAnalysis Analyze(string file) => new LogAnalyzer().AnalyzeFile(Samples.Path(file));

    private static Dictionary<string, int> CountsByType(GroupingResult result) =>
        result.Groups.ToDictionary(group => group.Example.Exception?.Type ?? NoException, group => group.Count);

    [Theory]
    [MemberData(nameof(KnownFormatFiles))]
    public void Known_formats_find_the_six_exception_problems_and_the_warning(string file)
    {
        var result = Analyze(file).Grouping;

        Assert.Equal(ExceptionProblems.Append(KeyValuePair.Create(NoException, 4)).OrderBy(p => p.Key), CountsByType(result).OrderBy(p => p.Key));
        Assert.Equal(36, result.EventCount);
        Assert.Equal(20, result.GroupedEventCount);
        Assert.Equal(0, result.DuplicatesSkipped);
    }

    [Fact]
    public void The_fallback_finds_the_same_problems_from_exceptions_and_level_words()
    {
        var result = Analyze("serilog-custom.log").Grouping;

        Assert.Equal(ExceptionProblems.Append(KeyValuePair.Create(NoException, 4)).OrderBy(p => p.Key), CountsByType(result).OrderBy(p => p.Key));
        Assert.Equal(20, result.EventCount); // the fallback only creates events grouping needs
    }

    [Theory]
    [MemberData(nameof(FilesWithAllExceptions))]
    public void The_http_status_of_a_failed_call_is_part_of_the_problem(string file)
    {
        var group = Analyze(file).Grouping.Groups.Single(g => g.Example.Exception?.Type == "System.Net.Http.HttpRequestException");

        Assert.Contains("http 422", group.Fingerprint.Key, StringComparison.Ordinal);
        Assert.Equal("HTTP status 422 (Unprocessable Entity) from a call to another service.", Assert.Single(group.Facts));
    }

    [Fact]
    public void A_lone_exception_is_one_group()
    {
        var group = Assert.Single(Analyze("plain-exception.txt").Grouping.Groups);
        Assert.Equal(1, group.Count);
        Assert.Equal(FingerprintKind.Exception, group.Fingerprint.Kind);
    }

    [Theory]
    [MemberData(nameof(KnownFormatFiles))]
    public void The_most_severe_and_most_frequent_problem_comes_first(string file)
    {
        var groups = Analyze(file).Grouping.Groups;

        // The digest job gave up once (Error), and has the most events of all the Error groups.
        Assert.Equal("System.Net.Mail.SmtpException", groups[0].Example.Exception?.Type);
        Assert.Null(groups[^1].Example.Exception); // the warning: the only group without an Error
    }

    [Theory]
    [MemberData(nameof(FilesWithAllExceptions))]
    public void Hangfire_retries_are_one_problem_with_the_jobs_counted(string file)
    {
        var group = Analyze(file).Grouping.Groups.Single(g => g.Example.Exception?.Type == "System.Net.Mail.SmtpException");

        var fact = Assert.Single(group.Facts);
        Assert.Contains("6 failed attempts across 2 jobs (42, 57)", fact, StringComparison.Ordinal);
        Assert.Contains("1 job gave up after the last retry (42)", fact, StringComparison.Ordinal);
        Assert.Equal(2, group.Messages.Count); // "Retry attempt n of 3..." and "Job was automatically deleted..."
    }

    [Theory]
    [MemberData(nameof(FilesWithAllExceptions))]
    public void The_postgres_error_behind_ef_core_becomes_a_fact(string file)
    {
        var group = Analyze(file).Grouping.Groups.Single(g => g.Example.Exception?.Type == "Microsoft.EntityFrameworkCore.DbUpdateException");

        Assert.Contains("postgres 23505 IX_Users_Email", group.Fingerprint.Key, StringComparison.Ordinal);
        Assert.Equal(
            "PostgreSQL error 23505 (unique_violation: a row with this unique value already exists), constraint IX_Users_Email, table public.Users.",
            Assert.Single(group.Facts));
        Assert.Contains(group.Hints, hint => hint.StartsWith("Microsoft.EntityFrameworkCore.DbUpdateException: ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("ilogger-simple.log", FingerprintKind.Message)]
    [InlineData("ilogger-json.log", FingerprintKind.Template)]
    [InlineData("serilog-compact.clef", FingerprintKind.Template)]
    [InlineData("nlog.log", FingerprintKind.Message)]
    [InlineData("serilog-custom.log", FingerprintKind.Message)]
    public void The_warning_is_grouped_by_template_where_the_format_keeps_it(string file, FingerprintKind kind)
    {
        var warning = Analyze(file).Grouping.Groups.Single(g => g.Example.Exception is null);

        Assert.Equal(kind, warning.Fingerprint.Kind);
        Assert.Equal(4, warning.Count);
        Assert.Single(warning.Messages); // order 1042, 1050, 1077, 1093: one message once the numbers are replaced
        Assert.EndsWith("Customer lookup returned no rows for order 1042", warning.Messages[0], StringComparison.Ordinal);
        Assert.NotEmpty(warning.Example.ContextBefore);
    }

    [Theory]
    [InlineData("ilogger-simple.log", true)]
    [InlineData("nlog.log", true)]
    [InlineData("serilog.log", false)] // no categories to guess from
    public void The_app_namespace_is_guessed_from_the_categories(string file, bool guessed)
    {
        var analysis = Analyze(file);

        Assert.Equal(guessed, analysis.AppPrefixesGuessed);
        Assert.Equal(guessed ? ["SampleApp."] : [], analysis.Classifier.AppPrefixes);
    }

    [Theory]
    [InlineData("ilogger-simple-timestamps.log", true)]
    [InlineData("serilog.log", true)]
    [InlineData("ilogger-simple.log", false)]
    [InlineData("serilog-console.log", false)]
    public void Groups_have_first_and_last_seen_when_the_format_has_timestamps(string file, bool hasTimestamps)
    {
        foreach (var group in Analyze(file).Grouping.Groups)
        {
            Assert.Equal(hasTimestamps, group.FirstSeen is not null);
            Assert.True(group.FirstSeen <= group.LastSeen || !hasTimestamps);
            Assert.True(group.FirstLine <= group.LastLine);
        }
    }
}
