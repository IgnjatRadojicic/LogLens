using System.Text.Json;
using System.Text.Json.Serialization;
using LogLens.Core.Grouping;

namespace LogLens.AI.Explaining;

/// <summary>
/// Remembers explanations by group fingerprint, so reopening a log (or another log with the same failure) shows them
/// at once instead of asking the model again. A small JSON file:
/// <code>
/// {
///   "version": 4,
///   "entries": {
///     "a41f09c2be": { "explanation": { "title": "…", … }, "modelId": "Phi-4-mini-instruct-generic-gpu:5", "explainedAt": "…" }
///   }
/// }
/// </code>
/// </summary>
/// <remarks>
/// Like <see cref="Foundry.VariantMemory"/>, the cache is a convenience: a missing, unreadable or broken file reads as
/// empty, and a failed save is reported but does not stop LogLens. A file of another <see cref="FormatVersion"/> is
/// ignored, so changing the prompt or the answer's shape can start over by raising the version. Thread-safe: the app
/// reads it on the UI thread while the explain queue writes from a worker.
/// </remarks>
public sealed class ExplanationCache(string filePath)
{
    /// <summary>Raise when explanations from older prompts should no longer be shown.</summary>
    public const int FormatVersion = 4;

    /// <summary><c>%LOCALAPPDATA%\LogLens\explanations.json</c>, next to <see cref="Foundry.VariantMemory"/>'s file.</summary>
    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogLens", "explanations.json");

    private readonly Lock _lock = new();
    private Dictionary<string, CachedExplanation>? _entries;

    public string FilePath => filePath;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return Entries.Count;
            }
        }
    }

    public bool TryGet(Fingerprint fingerprint, out CachedExplanation entry)
    {
        lock (_lock)
        {
            return Entries.TryGetValue(fingerprint.Id, out entry!);
        }
    }

    /// <summary>Stores an explanation and saves the file. Returns false when the file could not be written.</summary>
    public bool Set(Fingerprint fingerprint, Explanation explanation, string? modelId)
    {
        lock (_lock)
        {
            Entries[fingerprint.Id] = new CachedExplanation(explanation, modelId, DateTimeOffset.Now);
            return Write();
        }
    }

    /// <summary>Forgets everything and deletes the file. Returns false when the file could not be deleted.</summary>
    public bool Clear()
    {
        lock (_lock)
        {
            _entries = [];
            try
            {
                File.Delete(filePath);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    private Dictionary<string, CachedExplanation> Entries => _entries ??= Load();

    private Dictionary<string, CachedExplanation> Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(filePath), ExplanationCacheJson.Default.SavedCache);
            if (saved?.Version != FormatVersion || saved.Entries is null)
            {
                return [];
            }

            return saved.Entries
                .Where(pair => pair.Value?.Explanation is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return []; // FileNotFoundException and DirectoryNotFoundException are IOExceptions: nothing saved yet
        }
    }

    /// <summary>Temporary file, then a move over the old one: a crash halfway never leaves half a file.</summary>
    private bool Write()
    {
        var temporary = filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            var json = JsonSerializer.Serialize(new SavedCache(FormatVersion, Entries), ExplanationCacheJson.Default.SavedCache);
            File.WriteAllText(temporary, json);
            File.Move(temporary, filePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal sealed record SavedCache(int Version, Dictionary<string, CachedExplanation>? Entries);
}

/// <summary>One remembered explanation.</summary>
/// <param name="Explanation">What the model said.</param>
/// <param name="ModelId">Which model said it, as the service reported it; null when it did not say.</param>
/// <param name="ExplainedAt">When it was stored.</param>
public sealed record CachedExplanation(Explanation Explanation, string? ModelId, DateTimeOffset ExplainedAt);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(ExplanationCache.SavedCache))]
internal sealed partial class ExplanationCacheJson : JsonSerializerContext;
