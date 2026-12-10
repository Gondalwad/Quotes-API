using System.Security.Claims;
using QuotesApi.Models;
using QuotesApi.Repositories;

namespace QuotesApi.Extensions;

public static class CollectionEndpointExtensions
{
    public static WebApplication MapCollectionEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/collections").RequireAuthorization("can-edit-collections");
        
        group.MapPost("/", CreateCollection);

        group.MapPost("/{id:int}/items", AddItem);

        group.MapDelete("/{id:int}/items/{quoteId:int}", RemoveItem);

        group.MapDelete("/{id:int}", DeleteCollection);

        return app;
    }

    private static async Task<IResult> CreateCollection(
        CreateCollectionRequest request,
        ICollectionRepository repository,
        IClock clock,
        CancellationToken cancellationToken) // This is where cancellation token is passed by HttpContext atthe moment the HTTP request is made
    {
        Collection collection;

        try
        {
            collection = new Collection(
                request.Name, request.OwnerId);
        }
        catch (ArgumentException ex)
        {
            return Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    ["name"] = new[] { ex.Message }
                });
        }

        await repository.AddAsync(
            collection, cancellationToken);

        return Results.Created(
            $"/api/collections/{collection.Id}",
            collection);
    }

    private static async Task<IResult> AddItem(
        int id,
        AddCollectionItemRequest request,
        ICollectionRepository repository,
        IQuoteRepository quoteRepository,
        CancellationToken cancellationToken) // This is where cancellation token is passed by HttpContext at the moment the HTTP request is made
    {
        var collection = await repository.GetByIdAsync(
            id, cancellationToken);

        if (collection == null)
        {
            return Results.NotFound("Collection not found.");
        }

        var quote = await quoteRepository.GetByIdAsync(
            request.QuoteId, cancellationToken);

        if (quote == null)
        {
            return Results.NotFound("Quote not found.");
        }

        try
        {
            collection.AddItem(request.QuoteId, new SystemClock());
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { message = ex.Message });
        }

        await repository.UpdateAsync(
            collection, cancellationToken);

        return Results.Ok(collection);
    }

    private static async Task<IResult> RemoveItem(
        int id,
        int quoteId,
        ICollectionRepository repository,
        CancellationToken cancellationToken) 
    {
        var collection = await repository.GetByIdAsync(
            id, cancellationToken);

        if (collection == null)
        {
            return Results.NotFound("Collection not found.");
        }

        try
        {
            collection.RemoveItem(quoteId);
        }
        catch (InvalidOperationException ex)
        {
            return Results.NotFound(ex.Message);
        }

        await repository.UpdateAsync(
            collection, cancellationToken);

        return Results.NoContent();
    }

    // DELETE /api/collections/{id}: only the owner can delete a collection.
    private static async Task<IResult> DeleteCollection(
        int id,
        ICollectionRepository repository,
        ClaimsPrincipal user,
        CancellationToken cancellationToken)
    {
        var collection = await repository.GetByIdAsync(
            id, cancellationToken);

        if (collection == null)
        {
            return Results.NotFound("Collection not found.");
        }

        var userId = user.FindFirst("sub")?.Value;

        if (string.IsNullOrWhiteSpace(userId) ||
            collection.OwnerId != userId)
        {
            return Results.Forbid();
        }

        await repository.DeleteAsync(
            collection, cancellationToken);

        return Results.NoContent();
    }
}

public record CreateCollectionRequest(
    string Name, string OwnerId);

public record AddCollectionItemRequest(int QuoteId);