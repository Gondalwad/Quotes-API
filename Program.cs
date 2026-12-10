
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

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
);

// Register services
builder.Services.AddInfrastructure(builder.Configuration);

/*Configures OpenTelemetry distributed tracing to collect application, 
  database, and HTTP telemetry and export traces via OTLP to an observability backend.*/
builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource =>
        resource.AddService("QuotesApi"))
    .WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation()
            .AddEntityFrameworkCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddSource("QuotesApi")
            .AddOtlpExporter(options =>
            {
                options.Endpoint = new Uri(builder.Configuration["OpenTelemetry:Endpoint"] ?? "http://localhost:4317");
                options.Protocol = OtlpExportProtocol.Grpc;
            });
});

var app = builder.Build();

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

app.Run();

// Partial class for integration testing purposes
public partial class Program { }