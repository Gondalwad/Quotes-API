using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace QuotesApi.Data;

/// <summary>
/// Used only by the EF Core tools (`dotnet ef ...`), never at runtime.
///
/// With this factory the tools do not boot Program.cs, so they never read
/// the app's real connection string (user secrets / Key Vault / Azure SQL).
/// The connection string below points at a local placeholder database:
/// generating a migration does not connect to any database at all.
///
/// The Azure SQL database is managed outside EF Core for now: do not run
/// `dotnet ef database update` against it.
///
/// Add a migration after a model change:
///   dotnet ef migrations add &lt;Name&gt; --project QuotesApi.csproj
/// </summary>
public sealed class QuotesDbContextDesignTimeFactory
    : IDesignTimeDbContextFactory<QuotesDbContext>
{
    public QuotesDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlServer(
                "Server=localhost;Database=QuotesApi_DesignTime;" +
                "Trusted_Connection=True;TrustServerCertificate=True")
            .Options;

        return new QuotesDbContext(options);
    }
}
