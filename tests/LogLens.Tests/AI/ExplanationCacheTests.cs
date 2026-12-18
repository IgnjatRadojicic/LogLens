using LogLens.AI.Explaining;
using LogLens.Core.Grouping;

namespace LogLens.Tests.AI;

/// <summary>Each test gets its own folder under the temp directory, never the real %LOCALAPPDATA%\LogLens.</summary>
public sealed class ExplanationCacheTests : IDisposable
{
    private static readonly Fingerprint Sql = new(FingerprintKind.Exception, "SqlException|OrderService.Save");
    private static readonly Fingerprint Http = new(FingerprintKind.Exception, "HttpRequestException|PaymentClient.CaptureAsync");

    private static readonly Explanation Timeout = new(
        "Order save times out", ProblemKind.Crash, "database", ProblemSeverity.High,
        "Saving orders timed out.", "A long lock on the orders table.", "Shorten the transaction in OrderService.Save.", 0)
    {
        Evidence = new Evidence(EvidenceLevel.Medium, "the log does not state the cause"),
    };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "loglens-tests", Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_folder, "LogLens", "explanations.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void The_cache_is_empty_before_the_first_save()
    {
        var cache = new ExplanationCache(FilePath);

        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet(Sql, out _));
    }

    [Fact]
    public void A_stored_explanation_is_read_back_by_a_new_cache_with_its_model()
    {
        Assert.True(new ExplanationCache(FilePath).Set(Sql, Timeout, "Phi-4-mini-instruct-generic-gpu:5"));

        var cache = new ExplanationCache(FilePath);
        Assert.True(cache.TryGet(Sql, out var entry));
        Assert.Equal(Timeout, entry.Explanation);
        Assert.Equal("Phi-4-mini-instruct-generic-gpu:5", entry.ModelId);
        Assert.False(cache.TryGet(Http, out _));
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Enums_are_stored_as_words_so_the_file_stays_readable()
    {
        new ExplanationCache(FilePath).Set(Sql, Timeout, null);

        var json = File.ReadAllText(FilePath);
        Assert.Contains("\"severity\": \"High\"", json, StringComparison.Ordinal);
        Assert.Contains("\"level\": \"Medium\"", json, StringComparison.Ordinal);
        Assert.Contains($"\"version\": {ExplanationCache.FormatVersion}", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Clear_forgets_everything_and_deletes_the_file()
    {
        var cache = new ExplanationCache(FilePath);
        cache.Set(Sql, Timeout, null);

        Assert.True(cache.Clear());

        Assert.Equal(0, cache.Count);
        Assert.False(File.Exists(FilePath));
        Assert.False(new ExplanationCache(FilePath).TryGet(Sql, out _));
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("""{ "version": 99, "entries": { "x": { "explanation": null } } }""")]
    public void A_broken_file_or_one_of_another_version_reads_as_empty(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, content);

        var cache = new ExplanationCache(FilePath);

        Assert.Equal(0, cache.Count);
        Assert.True(cache.Set(Sql, Timeout, null)); // and it can still be written over
    }
}
