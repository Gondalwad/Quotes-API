
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Validators;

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

    // GET /api/quotes?page=1&size=10&search=...&author=...
    private static async Task<IResult> GetAllQuotes(
        IQuoteRepository repository,
        CancellationToken cancellationToken,
        int page = 1,
        int size = 10,
        string? search = null,
        string? author = null)
    {
        var errors = PaginationValidator.Validate(page, size);

        // Add filter errors, so one response lists every invalid parameter.
        foreach (var (key, messages) in QuoteValidator.ValidateFilters(search, author))
            errors[key] = messages;

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        // From the cache, or from the database if the page is not cached yet.
        var quotes = await repository.GetPageAsync(
            page, size, search, author, cancellationToken);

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
            : Results.Ok(QuoteResponse.From(quote));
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
            QuoteResponse.From(createdQuote));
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

        // Only the owner may delete it (checked by QuoteOwnerHandler).
        var result = await authorizationService.AuthorizeAsync(
            user, quote, "can-delete-quote");

    if (!result.Succeeded)
        return Results.Forbid();
        var deleted = await repository.DeleteAsync(
            id, cancellationToken);

        return deleted
            ? Results.NoContent()
            : Results.NotFound();
    }
}

// What clients see. The owner columns are internal: GET is anonymous.
public record QuoteResponse(
    int Id,
    string Author,
    string Text,
    DateTime CreatedAt)
{
    public static QuoteResponse From(Quote quote) =>
        new(quote.Id, quote.Author, quote.Text, quote.CreatedAt);
}

public record CreateQuoteRequest(
    string? Author,
    string? Text);
