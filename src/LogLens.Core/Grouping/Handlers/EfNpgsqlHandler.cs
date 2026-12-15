using System.Text.RegularExpressions;
using LogLens.Core.Exceptions;
using LogLens.Core.Logs;

namespace LogLens.Core.Grouping.Handlers;

/// <summary>
/// EF Core on PostgreSQL: a DbUpdateException only says "an error occurred while saving"; the real error is the
/// Npgsql.PostgresException inside it, with a SqlState (<c>23505</c>) and often a constraint (<c>IX_Users_Email</c>)
/// in its <c>Exception data:</c> block. Both go into the fingerprint, so two different constraint violations from
/// the same SaveChanges call are two problems, and become a fact with the code's meaning.
/// </summary>
public sealed partial class EfNpgsqlHandler(IReadOnlyDictionary<string, string> sqlStates) : IGroupHandler
{
    public IEnumerable<string> FingerprintParts(LogEvent logEvent) =>
        Find(logEvent.Exception) is { } error ? [$"postgres {error.SqlState} {error.Constraint}".TrimEnd()] : [];

    public IGroupTracker? Track(LogEvent logEvent) =>
        Find(logEvent.Exception) is { } error ? new Tracker(Describe(error)) : null;

    private string Describe(PostgresError error)
    {
        var text = $"PostgreSQL error {error.SqlState}";
        if (sqlStates.TryGetValue(error.SqlState, out var meaning))
        {
            text += $" ({meaning})";
        }

        if (error.Constraint is not null)
        {
            text += $", constraint {error.Constraint}";
        }

        if (error.Table is not null)
        {
            text += $", table {error.Table}";
        }

        return text + ".";
    }

    /// <summary>The first exception in the chain (inner or aggregate inner) that carries a Postgres error code.</summary>
    internal static PostgresError? Find(ExceptionInfo? exception)
    {
        if (exception is null)
        {
            return null;
        }

        var sqlState = exception.Data.GetValueOrDefault("SqlState");
        if (sqlState is null && exception.Type.EndsWith("PostgresException", StringComparison.Ordinal))
        {
            // Without the data block (some loggers drop it) the code still starts the message: "23505: duplicate key...".
            var match = CodeInMessageRegex().Match(exception.Message);
            sqlState = match.Success ? match.Groups["code"].Value : null;
        }

        if (sqlState is not null)
        {
            var table = exception.Data.GetValueOrDefault("TableName");
            var schema = exception.Data.GetValueOrDefault("SchemaName");
            return new PostgresError(
                sqlState,
                exception.Data.GetValueOrDefault("ConstraintName"),
                table is null || schema is null ? table : $"{schema}.{table}");
        }

        return Find(exception.Inner) ?? exception.AggregateInners.Select(Find).FirstOrDefault(found => found is not null);
    }

    internal sealed record PostgresError(string SqlState, string? Constraint, string? Table);

    private sealed class Tracker(string fact) : IGroupTracker
    {
        public void Observe(LogEvent logEvent)
        {
        }

        public IEnumerable<string> Facts() => [fact];
    }

    [GeneratedRegex(@"^(?<code>[0-9A-Z]{5}): ")]
    private static partial Regex CodeInMessageRegex();
}
