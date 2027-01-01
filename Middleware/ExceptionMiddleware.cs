
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Polly;
using QuotesApi.Data;

namespace QuotesApi.Middleware;

public class ExceptionMiddleware
{
    private const string RetryAfterSeconds = "10";

    // Timeout, or no connection to the server. SafeSqlRetryStrategy does not
    // retry these, but the caller may.
    private static readonly HashSet<int> ConnectionErrors =
        [-2, -1, 2, 53, 64, 121, 233, 258, 10053, 10054, 10060, 10061, 11001];

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(
        RequestDelegate next,
        ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException)
            when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Request cancelled: {Path}",
                context.Request.Path);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Unhandled exception for {Path}",
                context.Request.Path);

            if (context.Response.HasStarted)
                throw;

            context.Response.Clear();

            var unavailable = IsDependencyDown(ex);
            var status = unavailable
                ? StatusCodes.Status503ServiceUnavailable
                : StatusCodes.Status500InternalServerError;

            context.Response.StatusCode = status;
            if (unavailable)
                context.Response.Headers.RetryAfter = RetryAfterSeconds;

            var problem = new ProblemDetails
            {
                Status = status,
                Title = unavailable ? "Service Unavailable" : "Internal Server Error",
                Detail = unavailable
                    ? "The service is temporarily unavailable. Please try again."
                    : "An unexpected error occurred.",
                Instance = context.Request.Path
            };

            await context.Response.WriteAsJsonAsync(
                problem,
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
        }
    }

    // ExecutionRejectedException: Polly's open circuit, timeout or bulkhead.
    private static bool IsDependencyDown(Exception exception) => exception switch
    {
        RetryLimitExceededException or ExecutionRejectedException => true,
        SqlException sql => SafeSqlRetryStrategy.IsSafeToRetry(sql.Number) ||
                            ConnectionErrors.Contains(sql.Number),
        DbUpdateException { InnerException: { } inner } => IsDependencyDown(inner),
        _ => false
    };
}
