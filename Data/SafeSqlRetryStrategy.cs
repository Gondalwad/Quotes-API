using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace QuotesApi.Data;

/// <summary>
/// Retries only errors after which SQL Server has certainly saved nothing.
/// EF Core's own list also has dropped connections. There the change may have
/// been saved already, and a retry could add the same quote twice.
/// </summary>
public sealed class SafeSqlRetryStrategy(ExecutionStrategyDependencies dependencies)
    : SqlServerRetryingExecutionStrategy(
        dependencies,
        maxRetryCount: 5,
        maxRetryDelay: TimeSpan.FromSeconds(8),
        errorNumbersToAdd: null)
{
    private static readonly HashSet<int> SafeErrors =
    [
        40613, 4060, 4221,                        // unavailable, e.g. a paused database that is starting
        40501, 49918, 49919, 49920, 10928, 10929, // too busy
        1205                                      // deadlock: this transaction was rolled back
    ];

    public static bool IsSafeToRetry(int errorNumber) => SafeErrors.Contains(errorNumber);

    protected override bool ShouldRetryOn(Exception exception) =>
        exception is SqlException sql && IsSafeToRetry(sql.Number);
}

public static class SqlServerSetup
{
    /// <summary>The app's SQL Server settings, also used by the integration tests.</summary>
    public static DbContextOptionsBuilder UseQuotesSqlServer(
        this DbContextOptionsBuilder options, string? connectionString) =>
        options.UseSqlServer(connectionString, sql => sql
            .CommandTimeout(15)
            .ExecutionStrategy(d => new SafeSqlRetryStrategy(d)));
}
