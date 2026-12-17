using System.Text.Json;
using System.Text.Json.Serialization;

namespace LogLens.App.Services;

/// <summary>Which engine explains: the toolbar's backend dropdown.</summary>
public enum BackendChoice
{
    /// <summary>Phi Silica on a Copilot+ PC, otherwise Foundry Local.</summary>
    Automatic,
    PhiSilica,
    FoundryLocal,
}

/// <summary>
/// What the app remembers between runs: <c>%LOCALAPPDATA%\LogLens\app.json</c> (inside the package's own folder when
/// installed as MSIX). Missing or broken reads as the defaults; a failed save is ignored.
/// </summary>
public sealed class AppSettings
{
    public const int MaxRecent = 8;

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LogLens", "app.json");

    public BackendChoice Backend { get; set; } = BackendChoice.Automatic;

    public bool UseModel { get; set; } = true;

    /// <summary>Tools → Options: let Foundry Local try CPU variants (very slow), as the CLI's <c>--cpu</c>.</summary>
    public bool AllowCpu { get; set; }

    /// <summary>Tools → Options: start explaining as soon as a log is open (with Explain with Model on).</summary>
    public bool AutoExplain { get; set; } = true;

    public List<string> RecentLogs { get; set; } = [];

    public static AppSettings Load(string path)
    {
        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), AppSettingsJson.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, AppSettingsJson.Default.AppSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // remembering is a convenience
        }
    }

    /// <summary>Moves <paramref name="path"/> to the top of the recent list.</summary>
    public void AddRecent(string path)
    {
        RecentLogs.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentLogs.Insert(0, path);
        if (RecentLogs.Count > MaxRecent)
        {
            RecentLogs.RemoveRange(MaxRecent, RecentLogs.Count - MaxRecent);
        }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJson : JsonSerializerContext;
