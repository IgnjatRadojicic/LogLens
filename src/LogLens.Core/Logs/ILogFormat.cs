namespace LogLens.Core.Logs;

/// <summary>A reader for one log format: recognises its event lines and turns a file's lines into events.</summary>
public interface ILogFormat
{
    /// <summary>Short id used by <c>--format</c>, e.g. <c>ilogger-simple</c>.</summary>
    string Name { get; }

    /// <summary>True when the line is the first line of an event in this format. Auto-detection counts these.</summary>
    bool IsEventStart(string line);

    /// <summary>Reads all events, lazily, so large files are never loaded whole.</summary>
    IEnumerable<LogEvent> Read(IEnumerable<string> lines);
}
