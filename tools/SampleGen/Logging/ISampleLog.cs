namespace SampleGen.Logging;

/// <summary>The fake app logs through this, so the same scenario can be written by every logging library.</summary>
public interface ISampleLog
{
    void Info(string category, string template, params object?[] args);

    void Warn(string category, Exception? exception, string template, params object?[] args);

    void Error(string category, Exception exception, string template, params object?[] args);
}

public static class Categories
{
    public const string Hosting = "Microsoft.AspNetCore.Hosting.Diagnostics";
    public const string Lifetime = "Microsoft.Hosting.Lifetime";
    public const string HangfireRetry = "Hangfire.AutomaticRetryAttribute";
}
