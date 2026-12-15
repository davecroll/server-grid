using System.Linq.Expressions;
using Microsoft.AspNetCore.Components;

namespace ServerGrid.Blazor;

/// <summary>
/// Changes how a column of a <see cref="ServerGrid{TItem}"/> looks, or adds one the page needs. Columns come from the
/// grid's <see cref="GridSchema"/>: a <c>GridColumn</c> with a <see cref="Key"/> or <see cref="Property"/> overrides
/// one of them, matched by key (a <see cref="Property"/> gives its key by <see cref="GridKeys.FromExpression"/>, e.g.
/// <c>t =&gt; t.TradeDate</c> → <c>tradeDate</c>), and every parameter left unset keeps the schema's value. A
/// <c>GridColumn</c> with neither is a page-only column, such as an "Actions" column of buttons: it shows its
/// <see cref="CellTemplate"/>, after the schema's columns (or first, when <see cref="Pinned"/>), and cannot be sorted or
/// filtered, since the server has no such column.
/// </summary>
/// <remarks>
/// The server decides what a column supports: a page can turn sorting or filtering off with <see cref="Sortable"/> and
/// <see cref="Filterable"/>, but not on.
/// </remarks>
public sealed class GridColumn<TItem> : ComponentBase, IDisposable
{
    private bool _registered;
    private int? _lastWidth;
    private bool? _lastHidden;

    [CascadingParameter] internal ServerGrid<TItem>? Grid { get; set; }

    /// <summary>Key of the schema column to override. Use this or <see cref="Property"/>.</summary>
    [Parameter] public string? Key { get; set; }

    /// <summary>Member of <typeparamref name="TItem"/> whose schema column to override; the key is derived from the member path.</summary>
    [Parameter] public Expression<Func<TItem, object?>>? Property { get; set; }

    /// <summary>Header text. Defaults to the schema column's header, else its key.</summary>
    [Parameter] public string? Header { get; set; }

    /// <summary>Initial width in CSS pixels. Defaults to the schema width, else 140.</summary>
    [Parameter] public int? Width { get; set; }

    /// <summary>
    /// Pins the column to the left edge during horizontal scrolling. Defaults to the schema's <c>Pinned</c>; this grid
    /// pins on the left only, so a column the schema pins right scrolls normally.
    /// </summary>
    [Parameter] public bool? Pinned { get; set; }

    /// <summary>Hides the column initially. Defaults to the schema's <c>Hidden</c>. Users can still show/hide columns.</summary>
    [Parameter] public bool? Hidden { get; set; }

    /// <summary>Cell alignment. Defaults to right for numbers, centre for booleans, left otherwise.</summary>
    [Parameter] public GridAlign? Align { get; set; }

    /// <summary>Extra CSS class(es) for this column's cells.</summary>
    [Parameter] public string? CssClass { get; set; }

    /// <summary>False turns sorting off for this page. True cannot turn it on: only the schema can.</summary>
    [Parameter] public bool? Sortable { get; set; }

    /// <summary>False turns filtering off for this page. True cannot turn it on: only the schema can.</summary>
    [Parameter] public bool? Filterable { get; set; }

    /// <summary>.NET format string for the value (e.g. <c>N2</c>, <c>yyyy-MM-dd</c>). Defaults to the schema format.</summary>
    [Parameter] public string? Format { get; set; }

    /// <summary>
    /// Custom cell content. The row is passed as <typeparamref name="TItem"/>; sorting and filtering still use the
    /// column's value. Rows carry only what the grid's columns read, so read other members through a column (hidden if
    /// need be), not straight from the row.
    /// </summary>
    [Parameter] public RenderFragment<TItem>? CellTemplate { get; set; }

    /// <summary>The schema column key this override applies to; empty for a page-only column.</summary>
    internal string ResolvedKey { get; private set; } = "";

    /// <summary>Neither <see cref="Key"/> nor <see cref="Property"/>: a column of the page's own, not of the schema.</summary>
    internal bool IsPageOnly => Key is null && Property is null;

    protected override void OnParametersSet()
    {
        if (Grid is null) throw new InvalidOperationException($"{nameof(GridColumn<TItem>)} must be placed inside a {nameof(ServerGrid<TItem>)}.");

        var key = Key;
        if (key is null && Property is not null)
            key = GridKeys.FromExpression(Property)
                  ?? throw new InvalidOperationException($"GridColumn Property '{Property}' is not a simple member access; set Key instead.");
        if (IsPageOnly && CellTemplate is null)
            throw new InvalidOperationException("A GridColumn without a Key or Property is a page-only column and needs a CellTemplate.");
        if (key == "") throw new InvalidOperationException("GridColumn Key cannot be empty.");
        key ??= "";

        var widthChanged = _lastWidth != Width;
        var visibleChanged = _lastHidden != Hidden;
        _lastWidth = Width;
        _lastHidden = Hidden;

        if (_registered && key != ResolvedKey)
        {
            Grid.UnregisterOverride(this);
            _registered = false;
        }
        ResolvedKey = key;
        if (!_registered)
        {
            Grid.RegisterOverride(this);
            _registered = true;
        }
        else
        {
            Grid.OverrideChanged(this, widthChanged, visibleChanged);
        }
    }

    public void Dispose()
    {
        if (_registered) Grid?.UnregisterOverride(this);
        _registered = false;
    }
}
