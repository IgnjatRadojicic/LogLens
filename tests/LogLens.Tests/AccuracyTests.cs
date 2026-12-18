using System.Text.Json;
using System.Text.Json.Serialization;
using LogLens.Core;

namespace LogLens.Tests;

/// <summary>
/// The stored accuracy test (tests/accuracy): complete, and with the numbers that chapter 7 of the docs states. No
/// model runs here; tools/AccuracyRun asks it.
/// </summary>
public class AccuracyTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "accuracy");

    private static readonly IReadOnlyList<Key> Keys = Read<Key>("key.json");

    private static readonly IReadOnlyList<Answer> Phi = Read<Answer>("phi-4-mini.json");

    private static readonly Dictionary<string, Grades> Graded = Read<Grades>("grades.json").ToDictionary(g => g.Id);

    private static readonly string Chapter = File.ReadAllText(Path.Combine(Dir, "07-results.md"));

    [Fact]
    public void Every_problem_has_a_log_both_answers_and_grades()
    {
        var ids = Keys.Select(k => k.Id).Order().ToList();

        Assert.Equal(200, ids.Distinct().Count());
        Assert.Equal(ids, Directory.GetFiles(Path.Combine(Dir, "logs")).Select(f => Path.GetFileNameWithoutExtension(f)!).Order());
        Assert.Equal(ids, Phi.Select(a => a.Id).Order());
        Assert.Equal(ids, Read<Answer>("claude-opus.json").Select(a => a.Id).Order());
        Assert.Equal(ids, Graded.Keys.Order());
    }

    [Fact]
    public void Every_log_holds_exactly_one_problem() =>
        Assert.All(Directory.GetFiles(Path.Combine(Dir, "logs")), log =>
            Assert.Single(new LogAnalyzer().AnalyzeFile(log).Grouping.Groups));

    [Theory]
    [InlineData("All 200", null, null)]
    [InlineData("Easy", Level.Easy, null)]
    [InlineData("Medium", Level.Medium, null)]
    [InlineData("Hard", Level.Hard, null)]
    [InlineData("The log shows the cause", null, true)]
    [InlineData("The log shows only the symptom", null, false)]
    public void Chapter_7_states_the_stored_grades(string row, Level? level, bool? causeInLog)
    {
        var grades = Keys
            .Where(k => (level is null || k.Level == level) && (causeInLog is null || k.CauseInLog == causeInLog))
            .Select(k => Graded[k.Id])
            .ToList();

        Assert.Contains($"| {row} | {Share(grades, g => g.Phi)} | {Share(grades, g => g.Claude)} |", Chapter, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("high")]
    [InlineData("medium")]
    [InlineData("low")]
    public void Chapter_7_states_how_often_each_evidence_level_was_right(string level)
    {
        var grades = Phi.Where(a => a.Evidence == level).Select(a => Graded[a.Id].Phi).ToList();

        Assert.Contains(
            $"| **{char.ToUpperInvariant(level[0])}{level[1..]}** | {grades.Count} | {Count(grades, Grade.Right)} | {Count(grades, Grade.Partly)} | {Count(grades, Grade.Wrong)} |",
            Chapter,
            StringComparison.Ordinal);
    }

    [Fact]
    public void The_readme_states_the_stored_grades()
    {
        var readme = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "readme", "README.md"));
        var all = Graded.Values.Select(g => g.Phi).ToList();
        var high = Phi.Where(a => a.Evidence == "high").Select(a => Graded[a.Id].Phi).ToList();

        Assert.Contains($"| Right | {Percent(all, Grade.Right)}% (", readme, StringComparison.Ordinal);
        Assert.Contains($"decisive detail | {Percent(all, Grade.Partly)}% |", readme, StringComparison.Ordinal);
        Assert.Contains($"| Wrong | {Percent(all, Grade.Wrong)}% |", readme, StringComparison.Ordinal);
        Assert.Contains(
            $"**High** were right {Percent(high, Grade.Right)}% of the time and wrong {Percent(high, Grade.Wrong)}% of the time",
            readme,
            StringComparison.Ordinal);
    }

    private static double Percent(List<Grade> grades, Grade grade) =>
        Math.Round(100.0 * grades.Count(g => g == grade) / grades.Count, MidpointRounding.AwayFromZero);

    private static string Share(List<Grades> grades, Func<Grades, Grade> of)
    {
        var right = grades.Count(g => of(g) == Grade.Right);
        return $"{right} of {grades.Count} ({Math.Round(100.0 * right / grades.Count, MidpointRounding.AwayFromZero)}%)";
    }

    private static string Count(List<Grade> grades, Grade grade)
    {
        var count = grades.Count(g => g == grade);
        return $"{count} ({Percent(grades, grade)}%)";
    }

    private static List<T> Read<T>(string file) => JsonSerializer.Deserialize<List<T>>(File.ReadAllText(Path.Combine(Dir, file)), Json)!;

    public enum Level
    {
        Easy,
        Medium,
        Hard,
    }

    public enum Grade
    {
        Right,
        Partly,
        Wrong,
    }

    private sealed record Key(string Id, Level Level, bool CauseInLog);

    private sealed record Answer(string Id, string? Evidence);

    private sealed record Grades(string Id, Grade Phi, Grade Claude);
}
