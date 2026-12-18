using LogLens.AI.Explaining;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping;

namespace LogLens.Cli.Output;

/// <summary>Short texts about a group, shared by the console and the JSON output.</summary>
internal static class GroupText
{
    /// <summary>"Likely cause" only when the log states it; otherwise the model's cause is shown as a possibility.</summary>
    public static string CauseHeading(Explanation explanation) =>
        explanation.Evidence is { Level: not EvidenceLevel.High } ? "Possible cause" : "Likely cause";

    /// <summary>
    /// What went wrong in one line: <c>DbUpdateException ← PostgresException: 23505: duplicate key...</c>, or the
    /// message of an event without an exception.
    /// </summary>
    public static string Problem(ErrorGroup group)
    {
        if (group.Example.Exception is not { } exception)
        {
            return FirstLine(group.Example.Message);
        }

        var innermost = exception.Innermost;
        var types = innermost == exception ? ShortType(exception.Type) : $"{ShortType(exception.Type)} ← {ShortType(innermost.Type)}";
        var message = FirstLine(innermost.Message);
        return message.Length == 0 ? types : $"{types}: {message}";
    }

    /// <summary>The in-app methods nearest the cause, innermost exception first; the library ones when there are none.</summary>
    public static IReadOnlyList<string> Frames(ErrorGroup group, int count = Fingerprint.FrameCount)
    {
        if (group.Example.Exception is not { } exception)
        {
            return [];
        }

        var chain = new List<ExceptionInfo>();
        for (var current = exception; current is not null; current = current.Inner)
        {
            chain.Add(current);
        }

        chain.Reverse();
        var inApp = chain.SelectMany(e => e.InAppFrames).Select(f => f.Method).Distinct().Take(count).ToList();
        return inApp.Count > 0 ? inApp : [.. chain.SelectMany(e => e.Frames).Select(f => f.Method).Distinct().Take(count)];
    }

    /// <summary>The overview's Where cell: every app method the failure came from, else the nearest frame.</summary>
    public static string Where(ErrorGroup group) => group.Places.Count > 1
        ? string.Join('\n', group.Places.Select(ShortMethod))
        : Frames(group, 1) is [var frame] ? ShortMethod(frame) : "-";

    /// <summary><c>OrderService.CalculateTotal</c> from <c>SampleApp.Orders.OrderService.CalculateTotal</c>.</summary>
    public static string ShortMethod(string method)
    {
        var parts = method.Split('.');
        return parts.Length <= 2 ? method : string.Join('.', parts[^2..]);
    }

    public static string ShortType(string type) => type[(type.LastIndexOf('.') + 1)..];

    public static string FirstLine(string text)
    {
        var trimmed = text.Trim();
        var end = trimmed.IndexOfAny(['\r', '\n']);
        return end < 0 ? trimmed : trimmed[..end].TrimEnd();
    }

    public static string Cut(string text, int max) => text.Length <= max ? text : string.Concat(text.AsSpan(0, max - 1), "…");
}
