using System.Text.Json;
using System.Text.Json.Serialization;
using LogLens.Core.Exceptions;

namespace LogLens.Core.Configuration;

/// <summary>
/// What LogLens knows about a project, from the built-in defaults plus an optional <c>loglens.json</c>:
/// <code>
/// {
///   "appPrefixes": ["Plantitask."],          // replaces the guess from the log's categories
///   "libraryPrefixes": ["PayPalCheckoutSdk."], // added to the built-in list
///   "sqlStates": { "P0001": "raise_exception: a database function raised an error" },
///   "hints": { "Plantitask.Core.QuotaExceededException": "Expected when a free user hits the plan limit." },
///   "connectionFailures": ["RabbitMQ.Client.Exceptions.ConnectFailureException"] // added to the built-in list
/// }
/// </code>
/// </summary>
public sealed partial record LogLensOptions
{
    public const string FileName = "loglens.json";

    /// <summary>The app's namespaces. Empty means "guess them from the log".</summary>
    public IReadOnlyList<string> AppPrefixes { get; init; } = [];

    public IReadOnlyList<string> LibraryPrefixes { get; init; } = InAppClassifier.DefaultLibraryPrefixes;

    /// <summary>PostgreSQL error codes (SqlState) and what they mean, for the EF Core / Npgsql handler.</summary>
    public IReadOnlyDictionary<string, string> SqlStates { get; init; } = DefaultSqlStates;

    /// <summary>Advice for the model, by exception type: added to every group whose exception chain has that type.</summary>
    public IReadOnlyDictionary<string, string> Hints { get; init; } = DefaultHints;

    /// <summary>
    /// Exception types that mean a server could not be reached. When one is the innermost exception, the group is
    /// keyed by it and its message (the server), not by the app's frames: one outage is one problem, whichever
    /// method called the server.
    /// </summary>
    public IReadOnlyList<string> ConnectionFailures { get; init; } = DefaultConnectionFailures;

    public static readonly IReadOnlyDictionary<string, string> DefaultSqlStates = new Dictionary<string, string>
    {
        ["08006"] = "connection_failure: the connection to the database broke",
        ["22001"] = "string_data_right_truncation: a value is longer than its column allows",
        ["23502"] = "not_null_violation: a required column was left empty",
        ["23503"] = "foreign_key_violation: the row points to a row that does not exist, or is still referenced",
        ["23505"] = "unique_violation: a row with this unique value already exists",
        ["23514"] = "check_violation: a value breaks a CHECK constraint",
        ["28P01"] = "invalid_password: the database rejected the login",
        ["40001"] = "serialization_failure: a concurrent transaction conflicted; retrying usually works",
        ["40P01"] = "deadlock_detected: two transactions waited on each other",
        ["42703"] = "undefined_column: a column does not exist, often a missing migration",
        ["42P01"] = "undefined_table: a table does not exist, often a missing migration",
        ["53300"] = "too_many_connections: the connection limit was reached",
        ["57014"] = "query_canceled: the query was cancelled, usually by a command timeout",
    };

    public static readonly IReadOnlyDictionary<string, string> DefaultHints = new Dictionary<string, string>
    {
        ["System.NullReferenceException"] =
            "The top in-app frame is where a null value was used; look for an optional relation or lookup result that was not checked.",
        ["Microsoft.EntityFrameworkCore.DbUpdateException"] =
            "The real cause is the inner database exception; its SqlState and constraint name say which rule failed.",
        ["Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException"] =
            "Another request changed or deleted the row between reading and saving it.",
        ["System.Threading.Tasks.TaskCanceledException"] =
            "Usually a timeout (HttpClient.Timeout) or a request the client abandoned, not a bug in the code that awaited it.",
        ["System.Net.Http.HttpRequestException"] =
            "A call to another service failed; the status code or socket error says whether it is that service or the network.",
    };

    /// <summary>
    /// Npgsql, HttpClient and most clients wrap a SocketException, so it covers them. HttpRequestException itself is
    /// not here: a 404 or 500 is about the call that got it, and a timeout names no server.
    /// </summary>
    public static readonly IReadOnlyList<string> DefaultConnectionFailures =
    [
        "System.Net.Sockets.SocketException",
        "StackExchange.Redis.RedisConnectionException",
    ];

    // Declared after the default dictionaries on purpose: static members initialize in the order they are written.
    public static LogLensOptions Default { get; } = new();

    /// <summary>Defaults plus the file at <paramref name="path"/>; just the defaults when the file does not exist.</summary>
    /// <exception cref="InvalidDataException">The file is not valid JSON or is empty; the message names the file.</exception>
    public static LogLensOptions Load(string path)
    {
        if (!File.Exists(path))
        {
            return Default;
        }

        OptionsFile? file;
        try
        {
            file = JsonSerializer.Deserialize(File.ReadAllText(path), OptionsJson.Default.OptionsFile);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path} is not valid JSON: {e.Message}", e);
        }

        if (file is null)
        {
            throw new InvalidDataException($"{path} is empty.");
        }

        return Default with
        {
            AppPrefixes = file.AppPrefixes ?? Default.AppPrefixes,
            LibraryPrefixes = [.. Default.LibraryPrefixes, .. file.LibraryPrefixes ?? []],
            SqlStates = Merge(Default.SqlStates, file.SqlStates),
            Hints = Merge(Default.Hints, file.Hints),
            ConnectionFailures = [.. Default.ConnectionFailures.Union(file.ConnectionFailures ?? [], StringComparer.Ordinal)],
        };
    }

    private static Dictionary<string, string> Merge(IReadOnlyDictionary<string, string> defaults, Dictionary<string, string>? overrides)
    {
        var merged = defaults.ToDictionary();
        foreach (var (key, value) in overrides ?? [])
        {
            merged[key] = value;
        }

        return merged;
    }

    /// <summary>The file as written: every field optional.</summary>
    private sealed record OptionsFile(
        List<string>? AppPrefixes,
        List<string>? LibraryPrefixes,
        Dictionary<string, string>? SqlStates,
        Dictionary<string, string>? Hints,
        List<string>? ConnectionFailures);

    /// <summary>
    /// The JSON code for <see cref="OptionsFile"/>, generated at build time like VariantMemory's, so it also works in
    /// trimmed and AOT builds. Comments, trailing commas and field names in any case are allowed.
    /// </summary>
    [JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
    [JsonSerializable(typeof(OptionsFile))]
    private sealed partial class OptionsJson : JsonSerializerContext;
}
