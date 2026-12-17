using LogLens.Cli.Analysis;
using LogLens.Core;

namespace LogLens.Tests.Cli;

public class GroupMergerTests
{
    private static FileAnalysis Analyze(string name)
    {
        var path = Samples.Path(name);
        return new FileAnalysis(LogSource.From(path), new LogAnalyzer().AnalyzeFile(path));
    }

    [Fact]
    public void One_log_keeps_the_grouper_order_and_numbers_from_1()
    {
        var file = Analyze("serilog.log");

        var merged = GroupMerger.Merge([file]);

        Assert.Equal(file.Analysis.Grouping.Groups.Select(g => g.Fingerprint), merged.Select(g => g.Group.Fingerprint));
        Assert.Equal(Enumerable.Range(1, merged.Count), merged.Select(g => g.Number));
        Assert.All(merged, g => Assert.Single(g.Sources));
    }

    [Fact]
    public void The_same_problem_in_two_logs_is_one_group_with_both_counts()
    {
        var serilog = Analyze("serilog.log");
        var nlog = Analyze("nlog.log");

        var merged = GroupMerger.Merge([serilog, nlog]);

        var shared = merged.Where(g => g.Sources.Count == 2).ToList();
        Assert.NotEmpty(shared);
        foreach (var group in shared)
        {
            var first = serilog.Analysis.Grouping.Groups.Single(g => g.Fingerprint == group.Group.Fingerprint);
            var second = nlog.Analysis.Grouping.Groups.Single(g => g.Fingerprint == group.Group.Fingerprint);
            Assert.Equal(first.Count + second.Count, group.Group.Count);
            Assert.Equal(first.FirstLine, group.Group.FirstLine); // the first log's example
            Assert.Equal([first.Count, second.Count], group.Sources.Select(s => s.Count));
        }

        var total = serilog.Analysis.Grouping.Groups.Sum(g => g.Count) + nlog.Analysis.Grouping.Groups.Sum(g => g.Count);
        Assert.Equal(total, merged.Sum(g => g.Group.Count));
        Assert.Equal(Enumerable.Range(1, merged.Count), merged.Select(g => g.Number));
    }

    [Fact]
    public void Several_logs_are_sorted_by_level_then_count()
    {
        var merged = GroupMerger.Merge([Analyze("serilog.log"), Analyze("nlog.log")]);

        var keys = merged.Select(g => (Level: (int?)g.Group.HighestLevel ?? -1, g.Group.Count)).ToList();
        var sorted = keys.OrderByDescending(k => k.Level).ThenByDescending(k => k.Count).ToList();
        Assert.Equal(sorted, keys);
    }
}
