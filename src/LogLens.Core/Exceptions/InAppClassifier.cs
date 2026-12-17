namespace LogLens.Core.Exceptions;

/// <summary>
/// Decides whether a frame is the app's own code or library code, by the method's namespace prefix. With app
/// prefixes (e.g. <c>Plantitask.</c>) only methods starting with one of them are the app's; without, everything that
/// is not on the library list is.
/// </summary>
public sealed class InAppClassifier
{
    /// <summary>
    /// Common .NET libraries. Besides marking their frames, the list keeps the app-namespace guess away from the ones
    /// that log under their own names (MassTransit, Quartz, Duende...). More go in <c>loglens.json</c>'s
    /// <c>libraryPrefixes</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultLibraryPrefixes =
    [
        "System.",
        "Microsoft.",
        "lambda_method", // frames of compiled expression trees: "at lambda_method12(Closure, ...)"

        // Data access and messaging
        "Npgsql.", "MySqlConnector.", "Pomelo.", "Oracle.", "Dapper.", "StackExchange.", "RabbitMQ.", "Confluent.", "MassTransit.",

        // Jobs, logging, resilience
        "Hangfire.", "Quartz.", "Serilog.", "NLog.", "Polly.", "OpenTelemetry.",

        // Identity and cloud SDKs
        "Duende.", "IdentityServer4.", "OpenIddict.", "Azure.", "Amazon.", "Google.", "Grpc.",

        // Everyday helpers
        "Newtonsoft.", "AutoMapper.", "MediatR.", "FluentValidation.", "Swashbuckle.", "Castle.", "Autofac.", "Refit.",
        "RestSharp.", "MailKit.", "MimeKit.", "Stripe.", "Elastic.",
    ];

    public static InAppClassifier Default { get; } = new(DefaultLibraryPrefixes);

    private readonly string[] _libraryPrefixes;
    private readonly string[] _appPrefixes;

    public InAppClassifier(IEnumerable<string> libraryPrefixes, IEnumerable<string>? appPrefixes = null)
    {
        _libraryPrefixes = libraryPrefixes.ToArray();
        _appPrefixes = appPrefixes?.ToArray() ?? [];
    }

    public IReadOnlyList<string> LibraryPrefixes => _libraryPrefixes;

    /// <summary>When not empty, these alone decide what is the app's code.</summary>
    public IReadOnlyList<string> AppPrefixes => _appPrefixes;

    public bool IsInApp(string method) =>
        _appPrefixes.Length > 0
            ? StartsWithAny(method, _appPrefixes)
            : !StartsWithAny(method, _libraryPrefixes);

    /// <summary>
    /// Guesses the app's namespaces from the log's categories: ILogger names each logger after its class
    /// (<c>Plantitask.Infrastructure.Services.PayPalService</c>), so the first namespace segment of every category
    /// that is not a library's is the app's (<c>Plantitask.</c>). Empty when the log has no such categories.
    /// </summary>
    public static IReadOnlyList<string> GuessAppPrefixes(IEnumerable<string?> categories, IReadOnlyList<string> libraryPrefixes) =>
        categories
            .Where(category => !string.IsNullOrEmpty(category) && category.Contains('.') && !StartsWithAny(category, libraryPrefixes))
            .Select(category => category![..(category!.IndexOf('.') + 1)])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

    private static bool StartsWithAny(string text, IReadOnlyList<string> prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (text.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
