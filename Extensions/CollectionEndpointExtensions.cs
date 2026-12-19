using System.Security.Claims;
using QuotesApi.Features.Collections;
using QuotesApi.Features.Collections.Commands;
using QuotesApi.Features.Collections.Queries;

namespace QuotesApi.Extensions;

// Endpoints only deal with HTTP: read the request and the authenticated
// identity, build a command or query, call its handler and turn the
// result into a response. Rules live in the handlers and the aggregate.
public static class CollectionEndpointExtensions
{
    public static WebApplication MapCollectionEndpoints(
        this WebApplication app)
    {
        var group = app.MapGroup("/api/collections").RequireAuthorization("can-edit-collections");

        // Queries (read side)
        group.MapGet("/", GetMyCollections);

        group.MapGet("/{id:int}", GetCollectionDetails);

        // Commands (write side)
        group.MapPost("/", CreateCollection);

        group.MapPost("/{id:int}/items", AddItem);

        group.MapDelete("/{id:int}/items/{quoteId:int}", RemoveItem);

        group.MapDelete("/{id:int}", DeleteCollection);

        return app;
    }

    // GET /api/collections: only the caller's collections.
    private static async Task<IResult> GetMyCollections(
        ClaimsPrincipal user,
        GetMyCollectionsHandler handler,
        CancellationToken cancellationToken)
    {
        var owner = CollectionOwner.FromPrincipal(user);
        if (owner is null)
            return Results.Forbid();

        var collections = await handler.HandleAsync(
            new GetMyCollectionsQuery(owner), cancellationToken);

        return Results.Ok(collections);
    }

    // GET /api/collections/{id}: only the owner can read a collection.
    private static async Task<IResult> GetCollectionDetails(
        int id,
        ClaimsPrincipal user,
        GetCollectionDetailsHandler handler,
        CancellationToken cancellationToken)
    {
        var owner = CollectionOwner.FromPrincipal(user);
        if (owner is null)
            return Results.Forbid();

        var result = await handler.HandleAsync(
            new GetCollectionDetailsQuery(id, owner), cancellationToken);

        return result.Status switch
        {
            CollectionQueryStatus.Found => Results.Ok(result.Collection),
            CollectionQueryStatus.Forbidden => Results.Forbid(),
            _ => Results.NotFound(CollectionCommandResult.CollectionNotFound)
        };
    }

    // POST /api/collections: the owner is the authenticated user.
    private static async Task<IResult> CreateCollection(
        CreateCollectionRequest request,
        ClaimsPrincipal user,
        CreateCollectionHandler handler,
        CancellationToken cancellationToken) // This is where cancellation token is passed by HttpContext atthe moment the HTTP request is made
    {
        var owner = CollectionOwner.FromPrincipal(user);
        if (owner is null)
            return Results.Forbid();

        var result = await handler.HandleAsync(
            new CreateCollectionCommand(request.Name, owner), cancellationToken);

        if (result.Status == CollectionCommandStatus.Success)
        {
            return Results.Created(
                $"/api/collections/{result.Collection!.Id}",
                result.Collection);
        }

        return ToErrorResult(result);
    }

    // POST /api/collections/{id}/items: only the owner can add items.
    private static async Task<IResult> AddItem(
        int id,
        AddCollectionItemRequest request,
        ClaimsPrincipal user,
        AddCollectionItemHandler handler,
        CancellationToken cancellationToken) // This is where cancellation token is passed by HttpContext at the moment the HTTP request is made
    {
        var owner = CollectionOwner.FromPrincipal(user);
        if (owner is null)
            return Results.Forbid();

        var result = await handler.HandleAsync(
            new AddCollectionItemCommand(id, request.QuoteId, owner),
            cancellationToken);

        return result.Status == CollectionCommandStatus.Success
            ? Results.Ok(result.Collection)
            : ToErrorResult(result);
    }

    // DELETE /api/collections/{id}/items/{quoteId}: only the owner can remove items.
    private static async Task<IResult> RemoveItem(
        int id,
        int quoteId,
        ClaimsPrincipal user,
        RemoveCollectionItemHandler handler,
        CancellationToken cancellationToken)
    {
        var owner = CollectionOwner.FromPrincipal(user);
        if (owner is null)
            return Results.Forbid();

        var result = await handler.HandleAsync(
            new RemoveCollectionItemCommand(id, quoteId, owner),
            cancellationToken);

        return result.Status == CollectionCommandStatus.Success
            ? Results.NoContent()
            : ToErrorResult(result);
    }

    // DELETE /api/collections/{id}: only the owner can delete a collection.
    private static async Task<IResult> DeleteCollection(
        int id,
        ClaimsPrincipal user,
        DeleteCollectionHandler handler,
        CancellationToken cancellationToken)
    {
        var owner = CollectionOwner.FromPrincipal(user);
        if (owner is null)
            return Results.Forbid();

        var result = await handler.HandleAsync(
            new DeleteCollectionCommand(id, owner), cancellationToken);

        return result.Status == CollectionCommandStatus.Success
            ? Results.NoContent()
            : ToErrorResult(result);
    }

    // One place for the error conventions of every collection endpoint:
    // 400 invalid input, 404 missing, 403 not the owner, 409 rule broken.
    private static IResult ToErrorResult(CollectionCommandResult result) =>
        result.Status switch
        {
            CollectionCommandStatus.Invalid => Results.ValidationProblem(
                new Dictionary<string, string[]>
                {
                    ["name"] = new[] { result.Error! }
                }),
            CollectionCommandStatus.NotFound => Results.NotFound(result.Error),
            CollectionCommandStatus.Forbidden => Results.Forbid(),
            CollectionCommandStatus.Conflict => Results.Conflict(
                new { message = result.Error }),
            _ => throw new InvalidOperationException(
                $"Unexpected collection command status {result.Status}.")
        };
}

// The client only supplies the name. Ownership comes from the token;
// any "ownerId" sent in the body is ignored.
public record CreateCollectionRequest(string Name);

public record AddCollectionItemRequest(int QuoteId);
