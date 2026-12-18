using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using SampleGen.Accuracy;
using Shop.Hosting;
using static SampleGen.Accuracy.Kind;
using static SampleGen.Accuracy.Level;

namespace Shop.Inventory;

/// <summary>Stands in for the database: fails the way Npgsql and EF Core do.</summary>
internal sealed class StockDatabase(Exception failure)
{
    public void Execute(string sql) => throw (sql.Length > 0 ? failure : new ArgumentException("No SQL.", nameof(sql)));

    public void SaveChanges() =>
        throw (failure is PostgresException ? new DbUpdateException("An error occurred while saving the entity changes. See the inner exception for details.", failure) : failure);
}

internal sealed class StockRepository(StockDatabase db)
{
    public void Save(string sku) => db.SaveChanges();

    public void Remove(int productId) => db.SaveChanges();

    public void Reserve(string sku, int quantity) => db.SaveChanges();

    public void Search(string text) => db.Execute($"SELECT * FROM products WHERE name = '{text}'");

    public void Load() => db.Execute("SELECT id, sku, shelf FROM stock");
}

internal static class InventoryEndpoints
{
    private const string Api = "Shop.Inventory.StockController";
    private const string Ef = "Microsoft.EntityFrameworkCore.Database.Command";

    private static StockRepository Repo(Exception failure) => new(new(failure));

    private static StockRepository Repo(string state, string message, string? constraint = null, string? table = null, string? column = null) =>
        Repo(new PostgresException(message, "ERROR", "ERROR", state, tableName: table, columnName: column, constraintName: constraint));

    public static IEnumerable<Problem> Map() =>
    [
        new("db-duplicate-sku", Easy, Crash, true, "A product with the same SKU already exists; the unique index IX_products_sku refuses the second one.",
            log => log.Handle(Api, "Adding product {Sku} failed", () => Repo("23505", "duplicate key value violates unique constraint \"IX_products_sku\"", "IX_products_sku").Save("MUG-1"), "MUG-1")),
        new("db-foreign-key-delete", Medium, Crash, true, "The product is still used by order lines, so the foreign key FK_order_lines_products refuses to delete it.",
            log => log.Handle(Api, "Deleting product {ProductId} failed",
                () => Repo("23503", "update or delete on table \"products\" violates foreign key constraint \"FK_order_lines_products\" on table \"order_lines\"", "FK_order_lines_products").Remove(31), 31)),
        new("db-foreign-key-insert", Medium, Crash, true, "The new product points to a category that does not exist.",
            log => log.Handle(Api, "Adding product {Sku} failed",
                () => Repo("23503", "insert or update on table \"products\" violates foreign key constraint \"FK_products_categories\"", "FK_products_categories").Save("CAP-9"), "CAP-9")),
        new("db-not-null", Easy, Crash, true, "The product was saved without a name, and the column name does not allow null.",
            log => log.Handle(Api, "Adding product {Sku} failed",
                () => Repo("23502", "null value in column \"name\" of relation \"products\" violates not-null constraint", table: "products", column: "name").Save("PEN-4"), "PEN-4")),
        new("db-negative-stock", Medium, Crash, true, "Reserving 5 pieces would take the stock of 2 below zero, which the check constraint CK_stock_not_negative forbids.",
            log =>
            {
                log.Info(Api, "Reservation {ReservationId}: product {Sku} has {Stock} in stock", 5501, "BAG-3", 2);
                log.Handle(Api, "Reservation {ReservationId} for {Quantity} of {Sku} failed",
                    () => Repo("23514", "new row for relation \"stock\" violates check constraint \"CK_stock_not_negative\"", "CK_stock_not_negative").Reserve("BAG-3", 5), 5501, 5, "BAG-3");
            }),
        new("db-text-too-long", Easy, Crash, true, "A text of the product is longer than the 200 characters its column allows.",
            log => log.Handle(Api, "Updating product {Sku} failed", () => Repo("22001", "value too long for type character varying(200)").Save("MUG-2"), "MUG-2")),
        new("db-missing-column", Medium, Crash, true, "The column shelf does not exist in the database: the migration that adds it was not applied.",
            log =>
            {
                log.Info(Api, "Server {ServerId} started with pending migrations: {Migrations}", 4102, "20261210_AddShelf");
                log.Handle(Api, "GET /stock failed on server {ServerId}", () => Repo("42703", "column \"shelf\" does not exist").Load(), 4102);
            }),
        new("db-missing-table", Medium, Crash, true, "The table stock does not exist in this database; its migrations were never run or it is the wrong database.",
            log => log.Handle(Api, "GET /stock failed", () => Repo("42P01", "relation \"stock\" does not exist").Load())),
        new("db-sql-quote", Hard, Crash, true, "The search text contains an apostrophe, and Search puts it into the SQL text instead of passing a parameter; this is an SQL injection hole.",
            log => log.Handle(Api, "GET /products?name={Name} failed", () => Repo("42601", "syntax error at or near \"s\"").Search("Ana's mug"), "Ana's mug")),
        new("db-wrong-password", Easy, Crash, true, "The database refused the password of user shop.",
            log => log.Handle(Api, "GET /stock failed", () => Repo("28P01", "password authentication failed for user \"shop\"").Load())),
        new("db-refused", Easy, Crash, true, "No PostgreSQL server accepts connections at 10.0.4.12:5432: it is stopped or blocked.",
            log => log.Handle(Api, "GET /stock failed",
                () => Repo(new NpgsqlException("Failed to connect to 10.0.4.12:5432", new SocketException((int)SocketError.ConnectionRefused))).Load())),
        new("db-pool-exhausted", Hard, Crash, true, "All 100 connections of the pool are in use and none came back within 15 seconds: too many at once, or connections that are never disposed.",
            log => log.Handle(Api, "GET /stock failed",
                () => Repo(new NpgsqlException("The connection pool has been exhausted, either raise 'Max Pool Size' (currently 100) or 'Timeout' (currently 15 seconds) in your connection string.",
                    new TimeoutException("The operation has timed out."))).Load())),
        new("db-too-many-clients", Medium, Crash, true, "The PostgreSQL server has reached its connection limit, counting all apps together.",
            log => log.Handle(Api, "GET /stock failed", () => Repo("53300", "sorry, too many clients already").Load())),
        new("db-deadlock", Medium, Crash, true, "Two transactions updated the same stock rows in opposite order and waited for each other; PostgreSQL ended this one.",
            log =>
            {
                log.Info(Api, "Transfer {TransferId}: locked {First}, now updating {Second}", 8801, "MUG-1", "CAP-7");
                log.Info(Api, "Transfer {TransferId}: locked {First}, now updating {Second}", 8802, "CAP-7", "MUG-1");
                log.Handle(Api, "Transfer {TransferId} failed", () => Repo("40P01", "deadlock detected").Reserve("MUG-1", 1), 8802);
            }),
        new("db-statement-timeout", Medium, Crash, true, "The query ran longer than the command timeout of 30 seconds, so reading was given up; the log does not say why it is slow.",
            log =>
            {
                log.Info(Ef, "Request {RequestId}: executing DbCommand [CommandTimeout='{Timeout}'] SELECT id, sku, shelf FROM stock", 3302, 30);
                log.Handle(Api, "GET /stock failed, request {RequestId}", () => Repo(new NpgsqlException("Exception while reading from stream", new TimeoutException("Timeout during reading attempt"))).Load(), 3302);
            }),
        new("db-concurrency", Medium, Crash, true, "Another request changed or deleted the row between reading and saving, so the update matched 0 rows.",
            log => log.Handle(Api, "Updating product {Sku} failed",
                () => Repo(new DbUpdateConcurrencyException("The database operation was expected to affect 1 row(s), but actually affected 0 row(s); data may have been modified or deleted since entities were loaded.")).Save("MUG-1"), "MUG-1")),
        new("db-utc-kind", Hard, Crash, true, "The code saves a local DateTime into a timestamptz column, and Npgsql accepts only UTC there.",
            log => log.Handle(Api, "Updating product {Sku} failed",
                () => Repo(new ArgumentException("Cannot write DateTime with Kind=Local to PostgreSQL type 'timestamp with time zone', only UTC is supported.")).Save("PEN-2"), "PEN-2")),
        new("db-disk-full", Easy, Crash, true, "The database server's disk is full, so it cannot extend the table file.",
            log => log.Handle(Api, "Adding product {Sku} failed", () => Repo("53100", "could not extend file \"base/16384/24601\": No space left on device").Save("CUP-5"), "CUP-5")),
        new("db-low-stock", Easy, Expected, true, "The stock of PEN-2 fell to 3, below the reorder level of 10, and the app reports it as intended.",
            log => log.Warn(Api, null, "Stock of {Sku} is {Stock}, below the reorder level {Level}", "PEN-2", 3, 10)),
        new("db-slow-query", Hard, Handled, true, "The query has no limit or filter and read all 412,000 rows, which took 8.2 seconds.",
            log =>
            {
                log.Info(Ef, "Query {QueryId}: SELECT * FROM stock_moves, {Rows} rows read", 1701, 412000);
                log.Warn(Ef, null, "Query {QueryId} took {Elapsed} ms", 1701, 8214);
            }),
    ];
}
