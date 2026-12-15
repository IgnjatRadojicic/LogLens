using LogLens.Core.Exceptions;

namespace LogLens.Core.Logs;

/// <summary>One log event, whatever format it came from.</summary>
/// <param name="LineNumber">1-based line in the file where the event starts.</param>
/// <param name="Timestamp">When it was logged; null when the format writes no time (ASP.NET Core's default console).</param>
/// <param name="Level">Its level; null when the format does not say (the fallback reader can only guess).</param>
/// <param name="Category">Logger name, e.g. <c>SampleApp.Orders.OrdersController</c>; null when the format has none (Serilog's default text).</param>
/// <param name="Message">The rendered message, without the exception.</param>
/// <param name="Exception">The logged exception, parsed; null when there is none.</param>
public sealed record LogEvent(
    int LineNumber,
    DateTimeOffset? Timestamp,
    LogSeverity? Level,
    string? Category,
    string Message,
    ExceptionInfo? Exception)
{
    /// <summary>
    /// Up to 5 events logged just before this one, one line each (level, category, first message line). Only filled
    /// for events with an exception: it is what the model reads as "what happened just before".
    /// </summary>
    public IReadOnlyList<string> ContextBefore { get; init; } = [];
}

/// <summary>
/// Log levels, named LogSeverity so it does not clash with Microsoft.Extensions.Logging.LogLevel or NLog.LogLevel.
/// </summary>
public enum LogSeverity
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Critical,
}
