using System.Text.Json;
using LogLens.Core.Exceptions;

namespace LogLens.Tests.Exceptions;

/// <summary>
/// Round trip against real exceptions: SampleGen wrote each one's ToString() and, next to it, the true values read
/// from the exception object (tests/samples/exceptions/expected.json).
/// </summary>
public class ExceptionFixtureTests
{
    private static readonly string Dir = Path.Combine(AppContext.BaseDirectory, "samples", "exceptions");

    private static readonly IReadOnlyList<Fixture> Fixtures = JsonSerializer.Deserialize<List<Fixture>>(
        File.ReadAllText(Path.Combine(Dir, "expected.json")),
        new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    public static TheoryData<string> Files => [.. Fixtures.Select(f => f.File)];

    [Fact]
    public void All_six_distinct_exceptions_have_fixtures() => Assert.Equal(6, Fixtures.Count);

    [Theory]
    [MemberData(nameof(Files))]
    public void Fixture_parses_to_the_true_values(string file)
    {
        var fixture = Fixtures.Single(f => f.File == file);

        var parsed = new ExceptionParser().Parse(File.ReadAllText(Path.Combine(Dir, file)));

        Assert.NotNull(parsed);
        AssertMatches(fixture.Exception, parsed, file);
    }

    private static void AssertMatches(Truth truth, ExceptionInfo parsed, string path)
    {
        Assert.True(truth.Type == parsed.Type, $"{path}: type {parsed.Type}, expected {truth.Type}");
        Assert.True(truth.Message == parsed.Message, $"{path}: message\n{parsed.Message}\nexpected\n{truth.Message}");
        Assert.True(truth.FrameCount == parsed.Frames.Count, $"{path}: {parsed.Frames.Count} frames, expected {truth.FrameCount}");
        Assert.True(truth.FirstFrame == parsed.Frames.FirstOrDefault()?.Method, $"{path}: first frame {parsed.Frames.FirstOrDefault()?.Method}, expected {truth.FirstFrame}");

        // Exceptions may print only part of their Data (Npgsql leaves out InvariantSeverity), and FileName comes
        // from the "File name:" line rather than Data. So: whatever was parsed must be true, and something must be
        // parsed when the exception has data.
        foreach (var (key, value) in parsed.Data.Where(d => d.Key != "FileName"))
        {
            Assert.True(truth.Data.TryGetValue(key, out var expected), $"{path}: data key {key} is not on the exception");
            Assert.True(expected == value, $"{path}: data {key} = {value}, expected {expected}");
        }

        if (truth.Data.Count > 0)
        {
            Assert.True(parsed.Data.Count > 0, $"{path}: exception data was not parsed");
        }

        if (truth.Inner is null)
        {
            Assert.True(parsed.Inner is null, $"{path}: unexpected inner {parsed.Inner?.Type}");
        }
        else
        {
            Assert.True(parsed.Inner is not null, $"{path}: inner {truth.Inner.Type} missing");
            AssertMatches(truth.Inner, parsed.Inner, $"{path} > inner");
        }

        Assert.True(truth.AggregateInners.Count == parsed.AggregateInners.Count,
            $"{path}: {parsed.AggregateInners.Count} aggregate inners, expected {truth.AggregateInners.Count}");
        for (var i = 0; i < truth.AggregateInners.Count; i++)
        {
            AssertMatches(truth.AggregateInners[i], parsed.AggregateInners[i], $"{path} > aggregate #{i + 1}");
        }
    }

    private sealed record Fixture(string File, Truth Exception);

    private sealed record Truth(
        string Type,
        string Message,
        int FrameCount,
        string? FirstFrame,
        Dictionary<string, string> Data,
        Truth? Inner,
        List<Truth> AggregateInners);
}
