
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Middleware;
using QuotesApi.Models;
using Serilog;
using Serilog.Context;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
);

// Register services
builder.Services.AddInfrastructure(builder.Configuration);

var app = builder.Build();

// Enrich logs with the request TraceId
// to improve request tracing, correlation, and debugging.
app.Use(async (context, next) =>
{
    using (LogContext.PushProperty(
        "TraceId", context.TraceIdentifier))
    {
        await next();
    }
});

app.UseSerilogRequestLogging();
// Register exception middleware
app.UseMiddleware<ExceptionMiddleware>();

// Apply database migrations at startup
await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider
        .GetRequiredService<QuotesDbContext>();

    await dbContext.Database.MigrateAsync();
}

app.UseAuthentication();
app.UseAuthorization();
// Map API endpoints
app.MapAuthEndpoints();
app.MapQuoteEndpoints();

app.MapCollectionEndpoints();

app.Run();

// Partial class for integration testing purposes
public partial class Program { }