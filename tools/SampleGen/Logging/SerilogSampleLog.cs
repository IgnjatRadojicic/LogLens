using Serilog;
using Serilog.Core;
using Serilog.Formatting;

namespace SampleGen.Logging;

/// <summary>Serilog writing to a file, with the default text template, a custom template or a JSON formatter.</summary>
public sealed class SerilogSampleLog(Logger logger) : ISampleLog
{
    public void Info(string category, string template, params object?[] args) =>
        For(category).Information(template, args);

    public void Warn(string category, Exception? exception, string template, params object?[] args) =>
        For(category).Warning(exception, template, args);

    public void Error(string category, Exception exception, string template, params object?[] args) =>
        For(category).Error(exception, template, args);

    private ILogger For(string category) => logger.ForContext(Constants.SourceContextPropertyName, category);

    // WriteTo.File opens the file as soon as it is configured, so the old file is deleted before that
    // (the file sink appends).
    public static void WriteText(string path, Action<ISampleLog> scenario, string? outputTemplate = null)
    {
        File.Delete(path);
        var config = new LoggerConfiguration().MinimumLevel.Information();
        config = outputTemplate is null
            ? config.WriteTo.File(path)
            : config.WriteTo.File(path, outputTemplate: outputTemplate);
        Run(config, scenario);
    }

    public static void WriteJson(string path, ITextFormatter formatter, Action<ISampleLog> scenario)
    {
        File.Delete(path);
        Run(new LoggerConfiguration().MinimumLevel.Information().WriteTo.File(formatter, path), scenario);
    }

    private static void Run(LoggerConfiguration config, Action<ISampleLog> scenario)
    {
        using var logger = config.CreateLogger();
        scenario(new SerilogSampleLog(logger));
    }
}
