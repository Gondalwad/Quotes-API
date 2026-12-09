using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Quotes.Tests.Integration.Infrastructure;

/// <summary>
/// One SQL Server 2022 container for the whole test run.
/// Started before the first test, disposed after the last one
/// (xUnit collection fixture lifetime).
///
/// The container is shared, but databases are not: every test asks for
/// its own uniquely-named database, so tests never see each other's data.
/// </summary>
public sealed class SqlServerContainerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container =
        new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .Build();

    public Task InitializeAsync() => _container.StartAsync();

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();

    /// <summary>
    /// Connection string from the container, pointed at a brand-new
    /// database name. EF's MigrateAsync creates the database on first use.
    /// </summary>
    public string CreateDatabaseConnectionString()
    {
        var builder = new SqlConnectionStringBuilder(
            _container.GetConnectionString())
        {
            InitialCatalog = $"quotes_{Guid.NewGuid():N}"
        };

        return builder.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class SqlServerCollection
    : ICollectionFixture<SqlServerContainerFixture>
{
    public const string Name = "SqlServer";
}
