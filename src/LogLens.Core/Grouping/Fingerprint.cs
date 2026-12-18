using System.Security.Cryptography;
using System.Text;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping.Handlers;
using LogLens.Core.Logs;

namespace LogLens.Core.Grouping;

/// <summary>How a group's key was built, from the most stable kind of key to the least.</summary>
public enum FingerprintKind
{
    /// <summary>Exception type, innermost type and the top in-app frames (plus handler parts such as the SqlState).</summary>
    Exception,

    /// <summary>Category and ILogger EventId: stays the same even when the wording changes.</summary>
    EventId,

    /// <summary>Level, category and the message template, where the format keeps it.</summary>
    Template,

    /// <summary>Level, category and the message with its values replaced (<see cref="MessageNormalizer.Shape"/>).</summary>
    Message,
}

/// <param name="Key">Readable key, e.g. <c>System.NullReferenceException | System.NullReferenceException | SampleApp.Orders.OrderService.CalculateTotal</c>.</param>
public sealed record Fingerprint(FingerprintKind Kind, string Key)
{
    /// <summary>How many in-app frames go into an exception key.</summary>
    public const int FrameCount = 3;

    /// <summary>Short stable id of <see cref="Key"/>, for the CLI, the UI and the explanation cache.</summary>
    public string Id { get; } = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Key)))[..10];

    /// <summary>Every exception, at any level, and every Warning, Error or Critical event without one.</summary>
    public static bool IsGroupable(LogEvent logEvent) =>
        logEvent.Exception is not null || logEvent.Level >= LogSeverity.Warning;

    /// <summary>The most stable key the event offers: exception, then EventId, then template, then normalized message.</summary>
    /// <param name="connectionFailures">
    /// Innermost exception types that mean a server could not be reached: keyed by that exception and its message
    /// (which names the server), not by the frames, so every caller of a server that is down lands in one group.
    /// </param>
    public static Fingerprint For(LogEvent logEvent, IReadOnlyList<IGroupHandler> handlers, IReadOnlyCollection<string>? connectionFailures = null)
    {
        if (logEvent.Exception is { } exception)
        {
            var innermost = exception.Innermost;
            IEnumerable<string> parts = connectionFailures?.Contains(innermost.Type) == true
                ? [ConnectionFailurePart, innermost.Type, MessageNormalizer.Normalize(innermost.Message, keepPorts: true)]
                : [exception.Type, innermost.Type, .. FramesNearestTheCause(exception)];
            return new Fingerprint(FingerprintKind.Exception, Join(parts.Concat(handlers.SelectMany(h => h.FingerprintParts(logEvent)))));
        }

        if (logEvent.EventId is { } eventId and not 0 && logEvent.Category is not null)
        {
            return new Fingerprint(FingerprintKind.EventId, Join([logEvent.Category, eventId.ToString(System.Globalization.CultureInfo.InvariantCulture)]));
        }

        var level = logEvent.Level?.ToString() ?? "";
        var category = logEvent.Category ?? "";
        return logEvent.MessageTemplate is { } template
            ? new Fingerprint(FingerprintKind.Template, Join([level, category, template]))
            : new Fingerprint(FingerprintKind.Message, Join([level, category, MessageNormalizer.Shape(logEvent.Message)]));
    }

    /// <summary>
    /// The first <see cref="FrameCount"/> in-app methods, starting from the innermost exception (where it really
    /// failed) and moving outwards. Line numbers are left out so a rebuild does not split a group. Without in-app
    /// frames, the library frames; without any frames, the innermost message with its values replaced.
    /// </summary>
    /// <remarks>
    /// An AggregateException's own frames are left out: they only say where <c>Task.WaitAll</c> or <c>.Wait()</c> was
    /// called, and NLog drops them (it writes <c>AggregateException.Flatten()</c>, a copy that was never thrown), so
    /// the same failure would get one key from NLog and another from every other format.
    /// </remarks>
    internal static IEnumerable<string> FramesNearestTheCause(ExceptionInfo exception)
    {
        var chain = InnermostFirst(exception);
        var inApp = chain.SelectMany(e => e.InAppFrames).Select(f => f.Method).Distinct().Take(FrameCount).ToList();
        if (inApp.Count > 0)
        {
            return inApp;
        }

        var library = chain.SelectMany(e => e.Frames).Select(f => f.Method).Distinct().Take(FrameCount).ToList();
        return library.Count > 0 ? library : [MessageNormalizer.Normalize(exception.Innermost.Message)];
    }

    /// <summary>The app's method nearest to where the exception was thrown; null when no frame is the app's.</summary>
    public static string? NearestAppMethod(ExceptionInfo exception) =>
        InnermostFirst(exception).SelectMany(e => e.InAppFrames).Select(f => f.Method).FirstOrDefault();

    /// <summary>The exception chain from the innermost exception outwards, without AggregateExceptions' own frames.</summary>
    private static List<ExceptionInfo> InnermostFirst(ExceptionInfo exception)
    {
        var chain = new List<ExceptionInfo>();
        for (var current = exception; current is not null; current = current.Inner)
        {
            if (current.Type != AggregateExceptionType)
            {
                chain.Add(current);
            }
        }

        chain.Reverse();
        return chain;
    }

    private const string ConnectionFailurePart = "connection failure";

    private const string AggregateExceptionType = "System.AggregateException";

    private static string Join(IEnumerable<string> parts) => string.Join(" | ", parts);
}
