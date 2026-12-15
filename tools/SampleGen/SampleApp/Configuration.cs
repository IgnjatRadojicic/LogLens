namespace SampleApp.Configuration;

public sealed class SettingsLoader(ISampleLog log)
{
    public void LoadOrDefault(string path)
    {
        try
        {
            Load(path);
        }
        catch (Exception ex)
        {
            log.Error("SampleApp.Configuration.SettingsLoader", ex, "Settings could not be loaded, falling back to defaults");
        }
    }

    // Nested exception: InvalidOperationException ---> FileNotFoundException.
    private static void Load(string path)
    {
        try
        {
            ReadSettingsFile(path);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Failed to load settings from '{path}'.", ex);
        }
    }

    // Thrown by hand so the message does not contain this machine's drive or folders.
    private static string ReadSettingsFile(string path) =>
        throw new FileNotFoundException($"Could not find file '{path}'.", path);
}
