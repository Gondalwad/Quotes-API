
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
using Azure.Extensions.AspNetCore.Configuration.Secrets;
using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.Data.SqlClient;
using System.Data;

var builder = WebApplication.CreateBuilder(args);

var vaultUri = builder.Configuration["KeyVault:VaultUri"];

// Key Vault is opt-in: set KeyVault:VaultUri (user secrets or environment
// variable). The "Testing" environment used by the test suites never
// contacts Azure, so tests and CI need no Azure credentials.
if (!string.IsNullOrWhiteSpace(vaultUri) &&
    !builder.Environment.IsEnvironment("Testing"))
{
    // If this still fails the app stops, because its signing key may be missing.
    var secretOptions = new SecretClientOptions();
    secretOptions.Retry.MaxRetries = 5;
    secretOptions.Retry.NetworkTimeout = TimeSpan.FromSeconds(10);

    builder.Configuration.AddAzureKeyVault(
        new SecretClient(new Uri(vaultUri), new DefaultAzureCredential(), secretOptions),
        new KeyVaultSecretManager());
}

builder.Logging.ClearProviders();

// Register services
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddClientRateLimiting(builder.Configuration);

// Register the resilient HTTP client that downloads Entra's signing keys
builder.Services.AddHttpResilience();
/*Configures OpenTelemetry distributed tracing to collect application, 
  database, and HTTP telemetry and export traces via OTLP to an observability backend.*/
var connectionString =
    builder.Configuration["ApplicationInsights:ConnectionString"];

var telemetry = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource =>
        resource.AddService("QuotesApi"))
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

builder.Services.AddHealthChecks();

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

    // Apply EF Core SQL Server migrations only in the "Testing"
    // environment (isolated Testcontainers databases).
    // Azure SQL uses an existing, externally managed schema and is
    // never migrated from here.
    if (app.Environment.IsEnvironment("Testing"))
    {
        await dbContext.Database.MigrateAsync();
    }
}

// These three run in this order. The first two find the real client IP
// address (from Azure's ingress, then from our gateway if it proves its
// identity); the rate limiter then counts requests per address.
app.UseForwardedHeaders();
app.UseMiddleware<GatewayMiddleware>();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();
// Map API endpoints
app.MapAuthEndpoints();
app.MapQuoteEndpoints();

app.MapCollectionEndpoints();

// for health checks
app.MapHealthChecks("/health");

// ---------
// Removed the development-only API endpoints
// ---------
// Start the application
app.Run();

// Partial class for integration testing purposes
public partial class Program { }