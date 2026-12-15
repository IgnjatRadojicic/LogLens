namespace LogLens.Core.Logs;

/// <summary>Maps every logger's way of writing a level to <see cref="LogSeverity"/>.</summary>
public static class LevelNames
{
    private static readonly Dictionary<string, LogSeverity> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        // ILogger console      Serilog short   NLog / long names
        ["trce"] = LogSeverity.Trace, ["vrb"] = LogSeverity.Trace, ["trace"] = LogSeverity.Trace, ["verbose"] = LogSeverity.Trace,
        ["dbug"] = LogSeverity.Debug, ["dbg"] = LogSeverity.Debug, ["debug"] = LogSeverity.Debug,
        ["info"] = LogSeverity.Information, ["inf"] = LogSeverity.Information, ["information"] = LogSeverity.Information,
        ["warn"] = LogSeverity.Warning, ["wrn"] = LogSeverity.Warning, ["warning"] = LogSeverity.Warning,
        ["fail"] = LogSeverity.Error, ["err"] = LogSeverity.Error, ["error"] = LogSeverity.Error,
        ["crit"] = LogSeverity.Critical, ["ftl"] = LogSeverity.Critical, ["fatal"] = LogSeverity.Critical, ["critical"] = LogSeverity.Critical,
    };

    public static LogSeverity? Parse(string? name) =>
        name is not null && Names.TryGetValue(name, out var level) ? level : null;

    /// <summary>The systemd formatter's <c>&lt;n&gt;</c> prefix is a syslog priority: 3 error, 4 warning, 6 info, 7 debug.</summary>
    public static LogSeverity FromSyslogPriority(int priority) => priority switch
    {
        <= 2 => LogSeverity.Critical,
        3 => LogSeverity.Error,
        4 => LogSeverity.Warning,
        5 or 6 => LogSeverity.Information,
        _ => LogSeverity.Debug,
    };
}
