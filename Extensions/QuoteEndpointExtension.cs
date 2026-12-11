
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Validators;
using QuotesApi.Observability;
namespace QuotesApi.Extensions;

public static class QuoteEndpointExtensions
{
    public static WebApplication MapQuoteEndpoints(
        this WebApplication app)
    {
    var group = app.MapGroup("/api/quotes");

    group.MapGet("/", GetAllQuotes);
    group.MapGet("/{id:int}", GetQuoteById);

    group.MapPost("/", CreateQuote)
        .RequireAuthorization("can-edit-quotes");

    group.MapDelete("/{id:int}", DeleteQuote)
        .RequireAuthorization("can-edit-quotes");

    return app;
    }

    // GET /api/quotes?page=1&size=10
    private static async Task<IResult> GetAllQuotes(
        IQuoteRepository repository,
        CancellationToken cancellationToken,
        int page = 1,
        int size = 10)
    {
        // Artificial delay for telemetry testing purposes
        // using (var activity = Telemetry.Source.StartActivity("quotes.artificial-delay"))
        // {
        //     Thread.Sleep(1500);
        // }
        // removed artificial delay for telemetry testing purposes

        var errors = PaginationValidator.Validate(page, size);

        // The above validations are now handled by PaginationValidator

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var quotes = await repository.GetAllAsync(
            page, size, cancellationToken);

        return Results.Ok(quotes);
    }

    // GET /api/quotes/{id}
    private static async Task<IResult> GetQuoteById(
        int id,
        IQuoteRepository repository,
        CancellationToken cancellationToken)
    {
        var quote = await repository.GetByIdAsync(
            id, cancellationToken);

        return quote is null
            ? Results.NotFound()
            : Results.Ok(quote);
    }

    // POST /api/quotes
    private static async Task<IResult> CreateQuote(
        CreateQuoteRequest request,
        IQuoteRepository repository,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var errors = QuoteValidator.Validate(request.Author, request.Text);
        var ownerId = user.FindFirst("sub")?.Value;
        var ownerIssuer = user.FindFirst("iss")?.Value;

        // The above validations are now handled by QuoteValidator

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        if (string.IsNullOrWhiteSpace(ownerId) ||
            string.IsNullOrWhiteSpace(ownerIssuer))
        {
            return Results.Forbid();
        }
        var quote = Quote.Create(
            request.Author,
            request.Text,
            ownerId,
            ownerIssuer
        );

        var createdQuote = await repository.AddAsync(
            quote, cancellationToken);

        return Results.Created(
            $"/api/quotes/{createdQuote.Id}",
            createdQuote);
    }

    // DELETE /api/quotes/{id}
    private static async Task<IResult> DeleteQuote(
        int id,
        IQuoteRepository repository,
        ClaimsPrincipal user,
        IAuthorizationService authorizationService,
        CancellationToken cancellationToken)
    {
            var quote = await repository.GetByIdAsync(
        id, cancellationToken);

        if (quote is null)
            return Results.NotFound();

        var result = await authorizationService.AuthorizeAsync(
            user, id, "can-delete-quote");

    if (!result.Succeeded)
        return Results.Forbid();
        var deleted = await repository.DeleteAsync(
            id, cancellationToken);

        return deleted
            ? Results.NoContent()
            : Results.NotFound();
    }
}

public record CreateQuoteRequest(
    string? Author,
    string? Text);
