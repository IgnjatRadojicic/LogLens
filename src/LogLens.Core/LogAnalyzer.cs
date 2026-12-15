using LogLens.Core.Configuration;
using LogLens.Core.Exceptions;
using LogLens.Core.Grouping;
using LogLens.Core.Logs;

namespace LogLens.Core;

/// <summary>
/// Stages 1 to 3 in one call: decide what is the app's code, read the log, group the problems. This is what the CLI
/// and the UI call.
/// </summary>
public sealed class LogAnalyzer(LogLensOptions? options = null)
{
    /// <summary>How many events the app-namespace guess looks at.</summary>
    public const int GuessSampleSize = 2000;

    private readonly LogLensOptions _options = options ?? LogLensOptions.Default;

    public LogAnalysis AnalyzeFile(string path, string? formatName = null) =>
        Analyze(reader => reader.ReadFile(path, formatName));

    public LogAnalysis AnalyzeLines(IReadOnlyList<string> lines, string? formatName = null) =>
        Analyze(reader => reader.ReadLines(lines, formatName));

    private LogAnalysis Analyze(Func<LogReader, LogReadResult> read)
    {
        // Frames are marked in-app while the exceptions are parsed, so the app's namespaces must be known before the
        // real read. Without appPrefixes in loglens.json, a quick first read of the categories guesses them.
        var appPrefixes = _options.AppPrefixes;
        var guessed = false;
        if (appPrefixes.Count == 0)
        {
            var categories = read(new LogReader()).Events.Take(GuessSampleSize).Select(e => e.Category);
            appPrefixes = InAppClassifier.GuessAppPrefixes(categories, _options.LibraryPrefixes);
            guessed = appPrefixes.Count > 0;
        }

        var classifier = new InAppClassifier(_options.LibraryPrefixes, appPrefixes);
        var result = read(new LogReader(new ExceptionParser(classifier)));
        return new LogAnalysis(result.Format, classifier, guessed, new Grouper(_options).Group(result.Events));
    }
}

/// <param name="Format">The format the log was read as.</param>
/// <param name="Classifier">What counted as the app's code.</param>
/// <param name="AppPrefixesGuessed">True when the app's namespaces were guessed from the log rather than configured.</param>
/// <param name="Grouping">The problems found.</param>
public sealed record LogAnalysis(ILogFormat Format, InAppClassifier Classifier, bool AppPrefixesGuessed, GroupingResult Grouping);
