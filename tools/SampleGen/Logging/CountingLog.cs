namespace SampleGen.Logging;

/// <summary>Passes every call on and counts what was logged, so the samples come with their expected results.</summary>
public sealed class CountingLog(ISampleLog inner) : ISampleLog
{
    public int Events { get; private set; }

    public Dictionary<string, int> ByLevel { get; } = [];

    public Dictionary<string, int> ByExceptionType { get; } = [];

    public List<Exception> Exceptions { get; } = [];

    public void Info(string category, string template, params object?[] args)
    {
        Count("Information", null);
        inner.Info(category, template, args);
    }

    public void Warn(string category, Exception? exception, string template, params object?[] args)
    {
        Count("Warning", exception);
        inner.Warn(category, exception, template, args);
    }

    public void Error(string category, Exception exception, string template, params object?[] args)
    {
        Count("Error", exception);
        inner.Error(category, exception, template, args);
    }

    private void Count(string level, Exception? exception)
    {
        Events++;
        ByLevel[level] = ByLevel.GetValueOrDefault(level) + 1;
        if (exception is not null)
        {
            Exceptions.Add(exception);
            var type = exception.GetType().FullName!;
            ByExceptionType[type] = ByExceptionType.GetValueOrDefault(type) + 1;
        }
    }
}
