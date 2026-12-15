using System.Text.Json;

namespace LogLens.Tests;

/// <summary>Access to tests/samples (copied next to the test assembly) and their expected results.</summary>
internal static class Samples
{
    public static readonly string Dir = System.IO.Path.Combine(AppContext.BaseDirectory, "samples");

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Path(params string[] parts) => System.IO.Path.Combine([Dir, .. parts]);

    public static Expected Expected { get; } =
        JsonSerializer.Deserialize<Expected>(File.ReadAllText(Path("expected.json")), Json)!;

    public static IReadOnlyList<ExceptionFixture> ExceptionFixtures { get; } =
        JsonSerializer.Deserialize<List<ExceptionFixture>>(File.ReadAllText(Path("exceptions", "expected.json")), Json)!;
}

internal sealed record Expected(
    int Events,
    int EventsWithException,
    Dictionary<string, int> ByLevel,
    Dictionary<string, int> ByExceptionType,
    int DistinctProblems);

internal sealed record ExceptionFixture(string File, ExceptionTruth Exception);

internal sealed record ExceptionTruth(
    string Type,
    string Message,
    int FrameCount,
    string? FirstFrame,
    Dictionary<string, string> Data,
    ExceptionTruth? Inner,
    List<ExceptionTruth> AggregateInners);
