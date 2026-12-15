using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogLens.AI.Foundry;

/// <summary>
/// Remembers what happened to variants on this machine, for <see cref="VariantChooser"/>'s first sorting rules: the
/// variant that worked last time is tried first, and variants that crashed Foundry's host are tried last. It is a
/// small JSON file:
/// <code>
/// {
///   "lastWorking": "Phi-4-mini-instruct-generic-gpu:5",
///   "crashed": [ "phi-4-mini-instruct-openvino-gpu:2" ],
///   "savedAt": "2026-12-15T18:20:00+01:00"
/// }
/// </code>
/// </summary>
/// <remarks>
/// Remembering is a convenience, never a requirement: a missing, unreadable or broken file reads as "nothing
/// remembered", and a failed save is reported but does not stop LogLens from explaining. A crashed variant stays
/// remembered until it works again, e.g. when the user asks for it by id (<c>LOGLENS_MODEL</c>).
/// </remarks>
public sealed class VariantMemory(string filePath)
{
    /// <summary><c>%LOCALAPPDATA%\LogLens\foundry.json</c>: per user and per machine, like the choice itself.</summary>
    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogLens", "foundry.json");

    public string FilePath => filePath;

    /// <summary>What is remembered; <see cref="RememberedVariants.Nothing"/> when the file is missing or broken.</summary>
    public RememberedVariants Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize(File.ReadAllText(filePath), VariantMemoryJson.Default.SavedVariants);
            if (saved is null)
            {
                return RememberedVariants.Nothing;
            }

            var lastWorking = string.IsNullOrWhiteSpace(saved.LastWorking) ? null : saved.LastWorking;
            var crashed = (saved.Crashed ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).ToList();
            return new RememberedVariants(lastWorking, crashed);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // FileNotFoundException and DirectoryNotFoundException are IOExceptions: nothing saved yet.
            return RememberedVariants.Nothing;
        }
    }

    /// <summary>
    /// <paramref name="variantId"/> loaded and answered: try it first next time, and it no longer counts as crashed.
    /// Returns false when the file could not be written.
    /// </summary>
    public bool SaveWorking(string variantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variantId);
        var remembered = Load();
        return Write(variantId, remembered.CrashedIds.Where(id => !SameId(id, variantId)));
    }

    /// <summary>
    /// <paramref name="variantId"/> crashed Foundry's host: try it last next time, and no longer first if it worked
    /// before. Returns false when the file could not be written.
    /// </summary>
    public bool SaveCrashed(string variantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variantId);
        var remembered = Load();
        var lastWorking = remembered.LastWorkingId is { } id && SameId(id, variantId) ? null : remembered.LastWorkingId;
        var crashed = remembered.CrashedIds.Any(id => SameId(id, variantId))
            ? remembered.CrashedIds
            : [.. remembered.CrashedIds, variantId];
        return Write(lastWorking, crashed);
    }

    /// <summary>
    /// The variant that worked last time failed to load (without crashing): do not try it first next time.
    /// Returns false when the file could not be written.
    /// </summary>
    public bool ForgetWorking()
    {
        var remembered = Load();
        return remembered.LastWorkingId is null || Write(null, remembered.CrashedIds);
    }

    /// <summary>
    /// Writes a temporary file and then moves it over the old one, so a crash halfway leaves the old file or the new
    /// one, never half of one.
    /// </summary>
    private bool Write(string? lastWorking, IEnumerable<string> crashed)
    {
        var temporary = filePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            var json = JsonSerializer.Serialize(new SavedVariants(lastWorking, [.. crashed], DateTimeOffset.Now), VariantMemoryJson.Default.SavedVariants);
            File.WriteAllText(temporary, json);
            File.Move(temporary, filePath, overwrite: true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The catalog mixes case in ids, so ids are compared ignoring it.</summary>
    private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The file's content, as written.</summary>
internal sealed record SavedVariants(string? LastWorking, List<string>? Crashed, DateTimeOffset SavedAt);

/// <summary>
/// The JSON code for <see cref="SavedVariants"/>, generated at build time instead of found by reflection at run
/// time: it also works where reflection-based JSON is switched off (trimmed and AOT apps, file-based apps).
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(SavedVariants))]
internal sealed partial class VariantMemoryJson : JsonSerializerContext;

/// <param name="LastWorkingId">The variant that loaded and answered last time; null when none did yet.</param>
/// <param name="CrashedIds">Variants that crashed Foundry's host on this machine.</param>
public sealed record RememberedVariants(string? LastWorkingId, IReadOnlyList<string> CrashedIds)
{
    public static RememberedVariants Nothing { get; } = new(null, []);
}
