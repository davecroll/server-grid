using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace ServerGrid.AspNetCore;

/// <summary>
/// Writes a rows result in wire format. Leaf rows are written column by column through the grid's row accessor,
/// so only schema columns ever leave the server (whatever else the row type carries).
/// </summary>
internal sealed class GridRowsJsonResult(GridRowsResult result, GridDefinition grid) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        http.Response.ContentType = "application/json; charset=utf-8";
        var options = ServerGridJson.Options;
        await using var writer = new Utf8JsonWriter(http.Response.BodyWriter);
        writer.WriteStartObject();

        if (result.Groups is { } groups)
        {
            writer.WriteStartArray("groups");
            foreach (var group in groups)
            {
                writer.WriteStartObject();
                writer.WritePropertyName("key");
                ServerGridJson.WriteValue(writer, group.Key, options);
                writer.WriteNumber("childCount", group.ChildCount);
                writer.WriteStartObject("aggregates");
                foreach (var (key, value) in group.Aggregates)
                {
                    writer.WritePropertyName(key);
                    ServerGridJson.WriteValue(writer, value, options);
                }
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        else
        {
            var columns = grid.Schema.Columns;
            var accessor = grid.RowAccessor;
            writer.WriteStartArray("rows");
            foreach (var row in result.Rows ?? [])
            {
                writer.WriteStartObject();
                foreach (var column in columns)
                {
                    writer.WritePropertyName(column.Key);
                    ServerGridJson.WriteValue(writer, accessor.GetValue(row, column.Key), options);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        if (result.RowCount is { } count) writer.WriteNumber("rowCount", count);
        writer.WriteEndObject();
        await writer.FlushAsync(http.RequestAborted);
    }
}

internal sealed class GridValuesJsonResult(GridValuesResult result) : IResult
{
    public async Task ExecuteAsync(HttpContext http)
    {
        http.Response.ContentType = "application/json; charset=utf-8";
        await using var writer = new Utf8JsonWriter(http.Response.BodyWriter);
        writer.WriteStartObject();
        writer.WriteStartArray("values");
        foreach (var value in result.Values) ServerGridJson.WriteValue(writer, value, ServerGridJson.Options);
        writer.WriteEndArray();
        writer.WriteBoolean("hasBlanks", result.HasBlanks);
        writer.WriteBoolean("truncated", result.Truncated);
        writer.WriteEndObject();
        await writer.FlushAsync(http.RequestAborted);
    }
}
