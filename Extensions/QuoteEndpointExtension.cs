
using QuotesApi.Models;
using QuotesApi.Repositories;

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
        .RequireAuthorization();

    group.MapDelete("/{id:int}", DeleteQuote)
        .RequireAuthorization();

    return app;
    }

    // GET /api/quotes?page=1&size=10
    private static async Task<IResult> GetAllQuotes(
        IQuoteRepository repository,
        CancellationToken cancellationToken,
        int page = 1,
        int size = 10)
    {
        var errors = new Dictionary<string, string[]>();

        if (page < 1)
            errors["page"] = ["Page must be at least 1."];

        if (size < 1 || size > 100)
            errors["size"] = ["Size must be between 1 and 100."];

        if (page >= 1 && size >= 1 &&
            (long)(page - 1) * size > int.MaxValue)
        {
            errors["page"] = ["Page offset is too large."];
        }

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
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();

        if (string.IsNullOrWhiteSpace(request.Author))
            errors["author"] = ["Author is required."];

        if (string.IsNullOrWhiteSpace(request.Text))
            errors["text"] = ["Quote text is required."];

        if (errors.Count > 0)
            return Results.ValidationProblem(errors);

        var quote = new Quote
        {
            Author = request.Author!.Trim(),
            Text = request.Text!.Trim()
        };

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
        CancellationToken cancellationToken)
    {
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
