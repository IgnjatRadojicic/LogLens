using NLog;
using NLog.Config;
using NLog.Targets;

namespace SampleGen.Logging;

/// <summary>NLog writing to a file with its default layout: ${longdate}|${level:uppercase=true}|${logger}|${message:withexception=true}.</summary>
public sealed class NLogSampleLog(LogFactory factory) : ISampleLog
{
    public void Info(string category, string template, params object?[] args) =>
        factory.GetLogger(category).Info(template, args);

    public void Warn(string category, Exception? exception, string template, params object?[] args) =>
        factory.GetLogger(category).Warn(exception, template, args);

    public void Error(string category, Exception exception, string template, params object?[] args) =>
        factory.GetLogger(category).Error(exception, template, args);

    public static void WriteFile(string path, Action<ISampleLog> scenario)
    {
        File.Delete(path); // the file target appends
        var config = new LoggingConfiguration();
        config.AddRule(LogLevel.Info, LogLevel.Fatal, new FileTarget("file") { FileName = path });
        using var factory = new LogFactory { Configuration = config };
        scenario(new NLogSampleLog(factory));
        factory.Shutdown();
    }
}
