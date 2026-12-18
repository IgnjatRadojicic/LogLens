namespace SampleGen.Accuracy;

/// <summary>How much the log helps: the message says it, it takes some reasoning, or the first guess is wrong.</summary>
public enum Level
{
    Easy,
    Medium,
    Hard,
}

public enum Kind
{
    Crash,
    Handled,
    Expected,
}

/// <summary>
/// One problem of the accuracy test: code that fails, and the true cause, written before any model saw the log.
/// </summary>
/// <param name="Id">Also the log's file name.</param>
/// <param name="CauseInLog">False when the log shows only the symptom: then "the log does not show why" is right.</param>
/// <param name="Cause">Why it fails, read from the code.</param>
public sealed record Problem(string Id, Level Level, Kind Kind, bool CauseInLog, string Cause, Action<ISampleLog> Run);
