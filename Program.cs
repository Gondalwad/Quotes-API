
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Middleware;
using QuotesApi.Models;
using Serilog;
using Serilog.Context;
using System.Diagnostics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OpenTelemetry.Exporter;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

var vaultUri = builder.Configuration["KeyVault:VaultUri"];

// Key Vault is opt-in: set KeyVault:VaultUri (user secrets or environment
// variable). The "Testing" environment used by the test suites never
// contacts Azure, so tests and CI need no Azure credentials.
if (!string.IsNullOrWhiteSpace(vaultUri) &&
    !builder.Environment.IsEnvironment("Testing"))
{
    builder.Configuration.AddAzureKeyVault(
        new Uri(vaultUri),
        new DefaultAzureCredential());
}

builder.Logging.ClearProviders();

// Register services
builder.Services.AddInfrastructure(builder.Configuration);

/*Configures OpenTelemetry distributed tracing to collect application, 
  database, and HTTP telemetry and export traces via OTLP to an observability backend.*/
var connectionString =
    builder.Configuration["ApplicationInsights:ConnectionString"];

var telemetry = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource =>
        resource.AddService(serviceName: "QuotesApi"))
    .WithTracing(tracing =>
    {
        tracing
            .AddEntityFrameworkCoreInstrumentation()
            .AddSource("QuotesApi");
            
    });

if (!string.IsNullOrWhiteSpace(connectionString))
{
    telemetry.UseAzureMonitor(options =>
    {
        options.ConnectionString = connectionString;

        // Since 1.6.0 the default is a rate-limited sampler (5 traces/sec),
        // which silently drops requests, spans and their logs. Keep
        // everything so every request is available for KQL and alerts.
        options.SamplingRatio = 1.0f;
        options.TracesPerSecond = null;

        // The trace-based log filter drops request-scoped logs (it keeps a
        // log only when TraceFlags == Recorded exactly). With 100% sampling
        // it filters nothing useful, so turn it off and keep every log.
        options.EnableTraceBasedLogsSampler = false;
    });
}
else
{
    telemetry.WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddOtlpExporter(options =>
            {
                options.Endpoint = new Uri(
                    builder.Configuration["OpenTelemetry:Endpoint"]
                    ?? "http://localhost:4317");

                options.Protocol = OtlpExportProtocol.Grpc;
            });
    });
}

// Registered once. writeToProviders forwards Serilog events to the
// OpenTelemetry logger provider added by UseAzureMonitor, so they reach
// Application Insights with the request's trace context.
builder.Host.UseSerilog((context, services, configuration) =>
{
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext();
}, writeToProviders: true);

var app = builder.Build();

app.Logger.LogInformation(
    "Telemetry exporter: {TelemetryExporter}",
    string.IsNullOrWhiteSpace(connectionString)
        ? "OTLP (Jaeger)"
        : "Azure Monitor");

/*Adds the current request's TraceId to Serilog's LogContext,
   enabling log correlation and easier debugging across requests.*/
app.Use(async (context, next) =>
{
    var traceId = Activity.Current?.TraceId.ToString()
                ?? context.TraceIdentifier;

    using (LogContext.PushProperty("TraceId", traceId))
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

/* N+1 query debug endpoint for development environment for telemetry testing */
// if (app.Environment.IsDevelopment())
// {
//     app.MapGet("/api/debug/n-plus-one/", async (
//         QuotesDbContext dbContext,
//         CancellationToken cancellationToken) =>
//     {
//         // get ids of the first 10 quotes
//         var quoteIds = await dbContext.Set<Quote>()
//             .Select(q => q.Id)
//             .Take(10)
//             .ToListAsync(cancellationToken);

//         var quotes = new List<Quote>();
//         // fetch each quote individually to simulate N+1 query scenario
//         foreach (var id in quoteIds)
//         {
//             var quote = await dbContext.Set<Quote>()
//                 .AsNoTracking()
//                 .FirstOrDefaultAsync(
//                     q => q.Id == id,
//                     cancellationToken);

//             if (quote != null)
//             {
//                 quotes.Add(quote);
//             }
//         }

//         return Results.Ok(quotes);
//     });
// }
// replace above block of code with, 
if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/debug/n-plus-one/", async (
        QuotesDbContext dbContext,
        CancellationToken cancellationToken) =>
    {
        var quotes = await dbContext.Set<Quote>()
            .AsNoTracking()
            .Take(10)
            .ToListAsync(cancellationToken);

        return Results.Ok(quotes);
    });
}
/******************/

app.Run();

// Partial class for integration testing purposes
public partial class Program { }