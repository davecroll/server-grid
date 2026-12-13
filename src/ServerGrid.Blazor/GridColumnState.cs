using Microsoft.AspNetCore.Components;

namespace ServerGrid.Blazor;

/// <summary>
/// A column as the grid renders it: the schema column, the optional <see cref="GridColumn{TItem}"/> override, and
/// the user's runtime changes (width, visibility).
/// </summary>
internal sealed class GridColumnState<TItem>(GridColumnSchema schema)
{
    private const double DefaultWidth = 140;

    public GridColumnSchema Schema { get; } = schema;
    public GridColumn<TItem>? Override { get; private set; }

    public string Key => Schema.Key;
    public string Header => Override?.Header ?? Schema.Header ?? Schema.Key;
    public string? Format => Override?.Format ?? Schema.Format;
    public GridDataType DataType => Schema.DataType;
    public bool Nullable => Schema.Nullable;
    public bool Sortable => Schema.Sortable;
    public bool Filterable => Schema.Filterable;
    public bool Pinned => Override?.Pinned ?? Schema.Pinned == GridPinned.Left;
    public string? CssClass => Override?.CssClass;
    public RenderFragment<TItem>? CellTemplate => Override?.CellTemplate;

    public GridAlign Align => Override?.Align ?? DataType switch
    {
        GridDataType.Number => GridAlign.Right,
        GridDataType.Boolean => GridAlign.Center,
        _ => GridAlign.Left,
    };

    public double WidthPx { get; set; } = DefaultWidth;
    public bool IsVisible { get; set; } = true;

    /// <summary>Sticky left offset when pinned, recomputed on every render.</summary>
    public double PinnedLeft { get; set; }

    /// <summary>Attaches (or detaches, with null) an override and resets width and visibility to their defaults.</summary>
    public void Attach(GridColumn<TItem>? columnOverride)
    {
        Override = columnOverride;
        ResetWidth();
        ResetVisibility();
    }

    public void ResetWidth() => WidthPx = Math.Clamp(Override?.Width ?? Schema.Width ?? DefaultWidth, 40, 2000);

    public void ResetVisibility() => IsVisible = !(Override?.Hidden ?? Schema.Hidden);

    public string FormatValue(object? value) => GridFormat.Format(value, Format);
}
