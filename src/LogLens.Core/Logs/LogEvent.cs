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
    /// Up to <see cref="LogReader.ContextSize"/> events logged just before this one, one line each (level, category,
    /// first message line). Only filled for events that get grouped (an exception, or Warning and above): the model
    /// reads the ones that share a value with this event as "what happened just before".
    /// </summary>
    public IReadOnlyList<string> ContextBefore { get; init; } = [];

    /// <summary>
    /// ILogger's EventId, e.g. <c>1201</c> from <c>[LoggerMessage(EventId = 1201)]</c>; null when the format does not
    /// write one (Serilog, NLog). Most calls log 0, which means "none given".
    /// </summary>
    public int? EventId { get; init; }

    /// <summary>
    /// The message template before its values were filled in, e.g. <c>Payment capture failed for order {OrderId}</c>.
    /// Only formats that keep it have it: Serilog compact JSON (<c>@mt</c>) and ILogger JSON (<c>{OriginalFormat}</c>).
    /// </summary>
    public string? MessageTemplate { get; init; }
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
