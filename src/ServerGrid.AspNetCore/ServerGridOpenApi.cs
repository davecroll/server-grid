using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;

namespace ServerGrid.AspNetCore;

public static class ServerGridOpenApiExtensions
{
    /// <summary>
    /// Makes the OpenAPI document describe the grid endpoints as they behave on the wire:
    /// <list type="bullet">
    /// <item>protocol enums (sort direction, operators, aggregate functions, data types) as camelCase strings;</item>
    /// <item>the <c>gridId</c> route parameter as a choice of the registered grid ids.</item>
    /// </list>
    /// <code>builder.Services.AddOpenApi(o => o.AddServerGrids());</code>
    /// </summary>
    public static OpenApiOptions AddServerGrids(this OpenApiOptions options)
    {
        options.AddSchemaTransformer((schema, context, _) =>
        {
            var type = Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type;
            if (type.IsEnum && type.Assembly == typeof(GridQuery).Assembly)
            {
                schema.Type = JsonSchemaType.String | (schema.Type & JsonSchemaType.Null);
                schema.Format = null;
                schema.Enum = Enum.GetNames(type).Select(n => (JsonNode)JsonValue.Create(JsonNamingPolicy.CamelCase.ConvertName(n))).ToList();
            }
            return Task.CompletedTask;
        });

        options.AddOperationTransformer((operation, context, _) =>
        {
            if (!context.Description.ActionDescriptor.EndpointMetadata.OfType<ServerGridEndpointMetadata>().Any()) return Task.CompletedTask;
            var registry = context.ApplicationServices.GetService<IGridRegistry>();
            if (registry is null || operation.Parameters is null) return Task.CompletedTask;

            foreach (var parameter in operation.Parameters.OfType<OpenApiParameter>())
            {
                if (parameter is not { Name: "gridId", In: ParameterLocation.Path, Schema: OpenApiSchema schema }) continue;
                var ids = registry.GridIds.Order(StringComparer.Ordinal).ToList();
                schema.Enum = ids.Select(id => (JsonNode)JsonValue.Create(id)).ToList();
                parameter.Description = "Registered grids:\n\n" + string.Join("\n", ids.Select(id =>
                    $"- `{id}`: {registry.Find(id)?.Schema.Title ?? id}"));
            }
            return Task.CompletedTask;
        });

        return options;
    }
}
