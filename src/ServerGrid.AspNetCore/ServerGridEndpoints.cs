using System.ComponentModel;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ServerGrid.AspNetCore;

/// <summary>An entry of <c>GET {prefix}</c>.</summary>
public sealed record GridSummary(string Id, string? Title);

/// <summary>Marks endpoints mapped by <see cref="ServerGridEndpoints.MapServerGrids"/> (used by the OpenAPI transformers).</summary>
public sealed class ServerGridEndpointMetadata
{
    public static ServerGridEndpointMetadata Instance { get; } = new();
    private ServerGridEndpointMetadata() { }
}

public static class ServerGridEndpoints
{
    /// <summary>
    /// Maps the ServerGrid protocol (see docs/PROTOCOL.md) for every grid registered with <c>services.AddGrid(...)</c>:
    /// <list type="bullet">
    /// <item><c>GET {prefix}</c> — grids visible to the caller</item>
    /// <item><c>GET {prefix}/{gridId}/schema</c></item>
    /// <item><c>POST {prefix}/{gridId}/rows</c></item>
    /// <item><c>POST {prefix}/{gridId}/values</c></item>
    /// </list>
    /// Each grid's own authorization policy is enforced per request. Returns the route group for further conventions
    /// (CORS, rate limiting, a blanket RequireAuthorization, ...).
    /// </summary>
    public static RouteGroupBuilder MapServerGrids(this IEndpointRouteBuilder endpoints, string prefix = "/api/grids")
    {
        var group = endpoints.MapGroup(prefix)
            .WithTags("ServerGrid")
            .WithMetadata(ServerGridEndpointMetadata.Instance);

        group.MapGet("", async (HttpContext http) =>
        {
            var registry = http.RequestServices.GetService<IGridRegistry>();
            var visible = new List<GridSummary>();
            foreach (var id in registry?.GridIds ?? [])
            {
                var grid = registry!.Find(id)!;
                if (await AuthorizeAsync(http, grid) is null) visible.Add(new GridSummary(grid.Id, grid.Schema.Title));
            }
            return Results.Json(visible, ServerGridJson.Options);
        })
        .WithSummary("List grids")
        .WithDescription("Grids registered with AddGrid that the caller is allowed to open.")
        .Produces<IReadOnlyList<GridSummary>>();

        group.MapGet("{gridId}/schema", (HttpContext http, [Description(GridIdDescription)] string gridId) => Handle(http, gridId, (grid, _) =>
            Task.FromResult(Results.Json(grid.Schema, ServerGridJson.Options))))
        .WithSummary("Get a grid's schema")
        .WithDescription("Columns (types, filter/sort/group/aggregate abilities, formats), row key and capabilities. Front ends build their columns from this.")
        .Produces<GridSchema>()
        .ProducesGridErrors();

        group.MapPost("{gridId}/rows", (HttpContext http, [Description(GridIdDescription)] string gridId) => Handle(http, gridId, async (grid, context) =>
        {
            var query = await ReadAsync<GridQuery>(http);
            var result = await grid.GetRowsAsync(query, context, http.RequestAborted);
            return new GridRowsJsonResult(result, grid);
        }))
        .WithSummary("Get a block of rows or group rows")
        .WithDescription("""
            Returns leaf rows (`rows`) or, when `groupKeys` is shorter than `groupBy`, the group rows of the next level
            (`groups`, with child counts and aggregates). Rows contain only the grid's schema columns. See docs/PROTOCOL.md.
            """)
        .Accepts<GridQuery>("application/json")
        .Produces<GridRowsResult>()
        .ProducesGridErrors();

        group.MapPost("{gridId}/values", (HttpContext http, [Description(GridIdDescription)] string gridId) => Handle(http, gridId, async (grid, context) =>
        {
            var query = await ReadAsync<GridValuesQuery>(http);
            var result = await grid.GetValuesAsync(query, context, http.RequestAborted);
            return new GridValuesJsonResult(result);
        }))
        .WithSummary("Get a column's distinct values")
        .WithDescription("Excel-style value list for a set filter. The column's own filter is ignored unless includeOwnFilter is true; blanks are reported as hasBlanks.")
        .Accepts<GridValuesQuery>("application/json")
        .Produces<GridValuesResult>()
        .ProducesGridErrors();

        return group;
    }

    private const string GridIdDescription = "Id of a grid registered with AddGrid.";

    private static RouteHandlerBuilder ProducesGridErrors(this RouteHandlerBuilder builder) => builder
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status415UnsupportedMediaType)
        .Produces(StatusCodes.Status401Unauthorized)
        .Produces(StatusCodes.Status403Forbidden);

    private static async Task<IResult> Handle(HttpContext http, string gridId, Func<GridDefinition, GridContext, Task<IResult>> handler)
    {
        var grid = http.RequestServices.GetService<IGridRegistry>()?.Find(gridId);
        if (grid is null) return Results.Problem(statusCode: StatusCodes.Status404NotFound, title: $"Unknown grid '{gridId}'.");
        if (await AuthorizeAsync(http, grid) is { } denied) return denied;

        try
        {
            return await handler(grid, grid.CreateContext(http.RequestServices, http.User));
        }
        catch (GridQueryException ex)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid grid query.", detail: ex.Message);
        }
        catch (JsonException ex)
        {
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Malformed request body.", detail: ex.Message);
        }
        catch (UnsupportedContentTypeException)
        {
            return Results.Problem(statusCode: StatusCodes.Status415UnsupportedMediaType, title: "Send the request body as JSON (Content-Type: application/json).");
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return Results.StatusCode(499);
        }
    }

    /// <summary>Null when allowed, otherwise the 401/403 result.</summary>
    private static async Task<IResult?> AuthorizeAsync(HttpContext http, GridDefinition grid)
    {
        if (grid.AuthorizationPolicy is null) return null;
        if (http.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        if (grid.AuthorizationPolicy.Length == 0) return null;
        var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
        var result = await authorization.AuthorizeAsync(http.User, grid.AuthorizationPolicy);
        return result.Succeeded ? null : Results.Forbid();
    }

    private static async Task<T> ReadAsync<T>(HttpContext http) where T : class
    {
        if (!http.Request.HasJsonContentType()) throw new UnsupportedContentTypeException();
        return await http.Request.ReadFromJsonAsync<T>(ServerGridJson.Options, http.RequestAborted)
            ?? throw new GridQueryException("Request body is required.");
    }

    private sealed class UnsupportedContentTypeException : Exception;
}
