using System.Text;
using Microsoft.Extensions.Logging;

namespace SampleGen.Logging;

/// <summary>Microsoft.Extensions.Logging (ILogger) with one of the console formatters, written to a file.</summary>
public sealed class MelSampleLog(ILoggerFactory factory) : ISampleLog
{
    public void Info(string category, string template, params object?[] args) =>
        factory.CreateLogger(category).LogInformation(template, args);

    public void Warn(string category, Exception? exception, string template, params object?[] args) =>
        factory.CreateLogger(category).LogWarning(exception, template, args);

    public void Error(string category, Exception exception, string template, params object?[] args) =>
        factory.CreateLogger(category).LogError(exception, template, args);

    /// <summary>
    /// The console provider writes to Console.Out, which it captures when it is created, so Console.Out is pointed at
    /// the file first. Disposing the factory drains the provider's background queue before the file is closed.
    /// </summary>
    public static void WriteFile(string path, Action<ILoggingBuilder> addConsole, Action<ISampleLog> scenario)
    {
        var original = Console.Out;
        using var writer = new StreamWriter(path, append: false, new UTF8Encoding(false));
        Console.SetOut(writer);
        try
        {
            using var factory = LoggerFactory.Create(builder =>
            {
                builder.SetMinimumLevel(LogLevel.Information);
                addConsole(builder);
            });
            scenario(new MelSampleLog(factory));
        }
        finally
        {
            Console.SetOut(original);
        }
    }
}
