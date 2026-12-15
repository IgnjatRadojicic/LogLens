using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace SampleApp.Users;

public sealed class UserRepository
{
    // What EF Core does on SaveChanges when Postgres rejects the insert: DbUpdateException ---> PostgresException.
    public void Add(string email)
    {
        try
        {
            ExecuteInsert(email);
        }
        catch (PostgresException ex)
        {
            throw new DbUpdateException("An error occurred while saving the entity changes. See the inner exception for details.", ex);
        }
    }

    private static void ExecuteInsert(string email) =>
        throw new PostgresException(
            messageText: "duplicate key value violates unique constraint \"IX_Users_Email\"",
            severity: "ERROR",
            invariantSeverity: "ERROR",
            sqlState: PostgresErrorCodes.UniqueViolation,
            detail: $"Key (\"Email\")=({email}) already exists.",
            schemaName: "public",
            tableName: "Users",
            constraintName: "IX_Users_Email");
}

public sealed class AuthController(UserRepository users, ISampleLog log)
{
    public void Register(string email)
    {
        log.Info(Categories.Hosting, "Request starting HTTP/1.1 POST /api/auth/register");
        try
        {
            users.Add(email);
        }
        catch (Exception ex)
        {
            log.Error("SampleApp.Users.AuthController", ex, "Registering user {Email} failed", email);
        }
    }
}
