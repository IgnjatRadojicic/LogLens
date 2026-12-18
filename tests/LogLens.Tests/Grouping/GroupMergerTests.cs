using LogLens.Core;
using LogLens.Core.Grouping;

namespace LogLens.Tests.Grouping;

public class GroupMergerTests
{
    private static (string Name, LogAnalysis Analysis) Analyze(string name)
    {
        var path = Samples.Path(name);
        return (path, new LogAnalyzer().AnalyzeFile(path));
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
    public void The_same_problem_in_two_logs_keeps_the_places_of_both()
    {
        var file = Analyze("serilog.log");
        (string, LogAnalysis) WithPlaces(string name, params string[] places)
        {
            var groups = file.Analysis.Grouping.Groups;
            var changed = groups.Select((g, i) => i == 0 ? g with { Places = places } : g).ToList();
            return (name, file.Analysis with { Grouping = file.Analysis.Grouping with { Groups = changed } });
        }

        var merged = GroupMerger.Merge([WithPlaces("a.log", "App.A", "App.B"), WithPlaces("b.log", "App.B", "App.C")]);

        var group = merged.Single(g => g.Group.Fingerprint == file.Analysis.Grouping.Groups[0].Fingerprint);
        Assert.Equal(["App.A", "App.B", "App.C"], group.Group.Places);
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
