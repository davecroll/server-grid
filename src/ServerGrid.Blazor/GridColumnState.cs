using Microsoft.AspNetCore.Components;

namespace ServerGrid.Blazor;

/// <summary>
/// A column as the grid renders it: the schema column, the optional <see cref="GridColumn{TItem}"/> override, and
/// the user's runtime changes (width, visibility).
/// </summary>
internal sealed class GridColumnState<TItem>(GridColumnSchema schema, bool pageOnly = false)
{
    private const double DefaultWidth = 140;

    /// <summary>A page-only column (a <see cref="GridColumn{TItem}"/> with no key): display-only, under a key of its own.</summary>
    public static GridColumnState<TItem> ForPage(GridColumn<TItem> column, int index)
    {
        var state = new GridColumnState<TItem>(
            new GridColumnSchema { Key = $"$page{index}", Header = "", Sortable = false, Filterable = false }, pageOnly: true);
        state.Attach(column);
        return state;
    }

    public GridColumnSchema Schema { get; } = schema;
    public bool IsPageOnly { get; } = pageOnly;
    public GridColumn<TItem>? Override { get; private set; }

    public string Key => Schema.Key;
    public string Header => Override?.Header ?? Schema.Header ?? Schema.Key;
    public string? Format => Override?.Format ?? Schema.Format;
    public GridDataType DataType => Schema.DataType;
    public bool Nullable => Schema.Nullable;
    public bool Sortable => Schema.Sortable && Override?.Sortable != false;
    public bool Filterable => Schema.Filterable && Override?.Filterable != false;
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
