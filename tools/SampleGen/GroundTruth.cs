using System.Collections;

namespace SampleGen;

/// <summary>What LogLens's exception parser should recover from an exception's text, read from the object itself.</summary>
public sealed record ExceptionTruth(
    string Type,
    string Message,
    int FrameCount,
    string? FirstFrame,
    Dictionary<string, string> Data,
    ExceptionTruth? Inner,
    List<ExceptionTruth> AggregateInners);

public static class GroundTruth
{
    public static ExceptionTruth Describe(Exception exception)
    {
        // StackTrace holds only this exception's frames (inner exceptions have their own), plus async separator lines.
        var frames = (exception.StackTrace ?? "")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("at ", StringComparison.Ordinal))
            .ToList();

        var data = exception.Data
            .Cast<DictionaryEntry>()
            .ToDictionary(entry => entry.Key.ToString()!, entry => entry.Value?.ToString() ?? "");

        // AggregateException.ToString prints InnerExceptions[0] as the normal inner exception and the rest as
        // "---> (Inner Exception #n)" blocks.
        var aggregateInners = exception is AggregateException aggregate
            ? aggregate.InnerExceptions.Skip(1).Select(Describe).ToList()
            : [];

        return new ExceptionTruth(
            exception.GetType().FullName!,
            exception.Message.ReplaceLineEndings("\n"),
            frames.Count,
            frames.FirstOrDefault() is { } first ? first[3..first.IndexOf('(')] : null,
            data,
            exception.InnerException is null ? null : Describe(exception.InnerException),
            aggregateInners);
    }
}
