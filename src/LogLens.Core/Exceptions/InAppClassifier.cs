namespace LogLens.Core.Exceptions;

/// <summary>
/// Decides whether a frame is the app's own code or library code, by the method's namespace prefix.
/// The default list is fixed for now; Stage 3 loads it from loglens.json.
/// </summary>
public sealed class InAppClassifier
{
    public static readonly IReadOnlyList<string> DefaultLibraryPrefixes =
    [
        "System.",
        "Microsoft.",
        "Npgsql.",
        "Hangfire.",
        "Serilog.",
        "NLog.",
        "lambda_method", // frames of compiled expression trees: "at lambda_method12(Closure, ...)"
    ];

    public static InAppClassifier Default { get; } = new(DefaultLibraryPrefixes);

    private readonly string[] _libraryPrefixes;

    public InAppClassifier(IEnumerable<string> libraryPrefixes) => _libraryPrefixes = libraryPrefixes.ToArray();

    public IReadOnlyList<string> LibraryPrefixes => _libraryPrefixes;

    public bool IsInApp(string method)
    {
        foreach (var prefix in _libraryPrefixes)
        {
            if (method.StartsWith(prefix, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
