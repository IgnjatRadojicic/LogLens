using LogLens.Core;
using LogLens.Core.Configuration;

namespace LogLens.Cli.Analysis;

/// <summary>One log to analyze: a file, or standard input when the argument is <c>-</c>.</summary>
/// <param name="Name">What the report calls it: the path as typed, or <c>stdin</c>.</param>
/// <param name="Path">Full path of the file; null for standard input.</param>
internal sealed record LogSource(string Name, string? Path)
{
    public const string StdinArgument = "-";

    public static LogSource From(string argument) =>
        argument == StdinArgument ? new LogSource("stdin", null) : new LogSource(argument, System.IO.Path.GetFullPath(argument));

    /// <summary>Reads and groups this log. Standard input is read whole, from <paramref name="stdin"/>.</summary>
    public LogAnalysis Analyze(LogAnalyzer analyzer, string? formatName, TextReader stdin)
    {
        if (Path is not null)
        {
            return analyzer.AnalyzeFile(Path, formatName);
        }

        var lines = new List<string>();
        while (stdin.ReadLine() is { } line)
        {
            lines.Add(line);
        }

        return analyzer.AnalyzeLines(lines, formatName);
    }

    /// <summary>
    /// <paramref name="configPath"/> when given (it must exist); otherwise the first <c>loglens.json</c> next to a log
    /// file, then in the current folder; otherwise the defaults.
    /// </summary>
    public static LogLensOptions LoadOptions(string? configPath, IEnumerable<LogSource> sources)
    {
        if (configPath is not null)
        {
            if (!File.Exists(configPath))
            {
                throw new CliException($"The config file '{configPath}' does not exist.");
            }

            return Load(configPath);
        }

        var candidates = sources
            .Where(s => s.Path is not null)
            .Select(s => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(s.Path)!, LogLensOptions.FileName))
            .Append(System.IO.Path.Combine(Environment.CurrentDirectory, LogLensOptions.FileName));
        var found = candidates.FirstOrDefault(File.Exists);
        return found is null ? LogLensOptions.Default : Load(found);
    }

    private static LogLensOptions Load(string path)
    {
        try
        {
            return LogLensOptions.Load(path);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or IOException)
        {
            throw new CliException($"Could not read {path}: {e.Message}");
        }
    }
}

/// <summary>A log and what was found in it.</summary>
internal sealed record FileAnalysis(LogSource Source, LogAnalysis Analysis);

/// <summary>A problem with the input or the arguments: printed as one line, exit code 2, no stack trace.</summary>
internal sealed class CliException(string message) : Exception(message);
