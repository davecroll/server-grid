using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace ServerGrid.Blazor;

/// <summary>
/// Server-side data grid for Blazor Interactive Server. All data stays on the server: the component asks a registered
/// <see cref="GridDefinition"/> only for the rows currently in the viewport, renders them, and Blazor ships the
/// resulting HTML diff over the circuit. Columns come from the definition's <see cref="GridSchema"/>; optional
/// <see cref="GridColumn{TItem}"/> children override how individual columns look. Sorting, per-column Excel-style
/// filtering, quick search, column resizing/hiding and cell selection are all handled on the server; the only
/// JavaScript is a small scroll/resize shim.
/// </summary>
/// <typeparam name="TItem">
/// The row type the grid's data source returns (rows are passed to cell templates and <see cref="OnRowClick"/> as this type).
/// Use <see cref="object"/> or a dictionary type for sources whose rows are not POCOs.
/// </typeparam>
[CascadingTypeParameter(nameof(TItem))]
public partial class ServerGrid<TItem> : ComponentBase, IAsyncDisposable, IServerGrid
{
    private const string ModulePath = "./_content/ServerGrid.Blazor/ServerGrid.razor.js";

    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Inject] private IServiceProvider Services { get; set; } = default!;
    [Inject] private ILoggerFactory LoggerFactory { get; set; } = default!;

    /// <summary>Supplies the user for the grid's <see cref="GridContext"/> when the host cascades authentication state.</summary>
    [CascadingParameter] private Task<AuthenticationState>? AuthenticationState { get; set; }

    /// <summary>Id of a grid registered with <c>services.AddGrid(...)</c>. Set this or <see cref="Definition"/>.</summary>
    [Parameter] public string? Grid { get; set; }

    /// <summary>The grid to show, when not looked up by <see cref="Grid"/> id.</summary>
    [Parameter] public GridDefinition? Definition { get; set; }

    /// <summary><see cref="GridColumn{TItem}"/> overrides, and page-only columns.</summary>
    [Parameter] public RenderFragment? ChildContent { get; set; }

    /// <summary>
    /// Filter set by the page's own controls (a desk picker, a date range), ANDed with the grid's column filters on
    /// every request, value lists included. The grid reloads when its value changes, so building a new one on each
    /// render is fine. "Clear filters" leaves it alone. Build it from <see cref="ConditionFilter"/> and
    /// <see cref="SetFilter"/> on schema columns, combined with <see cref="GridFilter.All"/>.
    /// </summary>
    [Parameter] public GridFilter? ExternalFilter { get; set; }

    /// <summary>Extra toolbar content, at the right end of the toolbar (e.g. page filters, links or buttons).</summary>
    [Parameter] public RenderFragment? ToolbarContent { get; set; }

    /// <summary>
    /// The toolbar's parts in a layout of the page's own, in place of the default title, <see cref="GridSearch"/>,
    /// <see cref="GridClearFilters"/> and <see cref="GridStatus"/>; the grid's "Clear sort" and "Columns" stay at its
    /// end. The parts find the grid themselves here. To put a part elsewhere on the page, give the grid a
    /// <see cref="Handle"/> and the part the same handle as <c>Grid</c>.
    /// </summary>
    [Parameter] public RenderFragment? Toolbar { get; set; }

    /// <summary>
    /// Connects the grid to toolbar parts placed elsewhere on the page (<see cref="GridSearch"/> and the others, given
    /// the same handle as <c>Grid</c>). The page creates it: <c>private readonly GridHandle _trades = new();</c>.
    /// </summary>
    [Parameter] public GridHandle? Handle { get; set; }

    /// <summary>Fixed row height in pixels. Required for virtualisation maths.</summary>
    [Parameter] public float RowHeight { get; set; } = 30;

    /// <summary>CSS height of the scrolling viewport.</summary>
    [Parameter] public string Height { get; set; } = "calc(100vh - 12rem)";

    [Parameter] public bool ShowToolbar { get; set; } = true;
    [Parameter] public bool ShowStatusBar { get; set; } = true;
    [Parameter] public bool AllowColumnResize { get; set; } = true;

    /// <summary>Shows scroller internals (anchor row, rendered window, fetch count) in the status bar.</summary>
    [Parameter] public bool ShowDiagnostics { get; set; }

    /// <summary>Maximum number of distinct values shown in a filter drop-down before the list is truncated (use search to narrow).</summary>
    [Parameter] public int MaxFilterValues { get; set; } = 250;

    /// <summary>Rows rendered beyond the visible area in the direction of travel. Together with <see cref="FetchMargin"/> this is the
    /// "runway" the browser can scroll through natively before the server is asked for a new window.</summary>
    [Parameter] public int OverscanCount { get; set; } = 40;

    /// <summary>Rows kept rendered behind the visible area (opposite to the direction of travel).</summary>
    [Parameter] public int OverscanBehind { get; set; } = 15;

    /// <summary>A new window is fetched when the visible rows come within this many rows of the rendered window's edge.</summary>
    [Parameter] public int FetchMargin { get; set; } = 10;

    /// <summary>
    /// Guess of how many rows fit in the viewport, used to fetch the first window during the initial render instead of
    /// waiting a round trip for the browser to report its size. A wrong guess only costs one extra fetch.
    /// </summary>
    [Parameter] public int InitialVisibleRows { get; set; } = 30;

    /// <summary>
    /// Browsers cap element heights (Chrome ≈16.7M px, Firefox ≈17.9M px). When rows × RowHeight exceeds this the
    /// scrollbar is scaled: the thumb maps proportionally onto the row range while wheel/keyboard scrolling stays row-accurate.
    /// </summary>
    [Parameter] public double MaxScrollHeight { get; set; } = 15_000_000;

    [Parameter] public EventCallback<TItem> OnRowClick { get; set; }

    /// <summary>
    /// Raised when rows fail to load, with the exception. The grid shows a message and a Retry button either way:
    /// the exception's message for an invalid query or missing access, otherwise a generic message (the exception is
    /// logged under <c>ServerGrid.Blazor</c>, never shown to the user).
    /// </summary>
    [Parameter] public EventCallback<Exception> OnLoadError { get; set; }

    /// <summary>Placeholder of the quick-search box.</summary>
    [Parameter] public string SearchPlaceholder { get; set; } = "Search…";

    /// <summary>
    /// The quick-search text, when the page keeps it (in the URL, in its own state): <c>@bind-QuickSearch="_search"</c>.
    /// The grid searches for it after a short debounce, and reports every change through
    /// <see cref="QuickSearchChanged"/> (typing in a <see cref="GridSearch"/>, "Clear filters"). Leave it unset and the
    /// grid keeps the text itself.
    /// </summary>
    [Parameter] public string? QuickSearch { get; set; }

    /// <summary>Raised when the search text changes in the grid: a <see cref="GridSearch"/> box, or "Clear filters".</summary>
    [Parameter] public EventCallback<string?> QuickSearchChanged { get; set; }

    /// <summary>
    /// Classes added to the root element (<c>sg-root</c>). The look is set by CSS custom properties on it
    /// (<c>--sg-accent</c>, <c>--sg-border</c>, <c>--sg-font</c>, ...: see the README); for anything else, style the
    /// grid's classes from a page's isolated CSS with <c>::deep</c>.
    /// </summary>
    [Parameter] public string? CssClass { get; set; }

    /// <summary>Toolbar title. Defaults to the schema's title.</summary>
    [Parameter] public string? Title { get; set; }

    private GridDefinition? _definition;
    private string? _definitionError;
    private GridContext? _context;
    private readonly List<GridColumnState<TItem>> _columns = [];
    private readonly Dictionary<string, GridColumn<TItem>> _overrides = [];
    private readonly List<GridColumn<TItem>> _pageColumns = [];
    private int _pageColumnCount;
    private string? _externalFilterKey;

    private readonly List<GridSort> _sorts = [];
    private readonly Dictionary<string, GridFilter> _filters = [];
    private string? _quickSearch;
    private string _quickSearchInput = string.Empty;
    private string? _quickSearchParameter;
    private CancellationTokenSource? _searchDebounce;
    private readonly CancellationTokenSource _disposed = new();

    private ElementReference _viewportElement;
    private IJSObjectReference? _module;
    private IJSObjectReference? _scroller;
    private DotNetObjectReference<ViewportBridge>? _bridge;

    // Viewport geometry as last reported by the browser.
    private double _scrollTop;
    private double _clientHeight;
    private bool _viewportKnown;

    // Anchor = the row at the top of the viewport and how far it is scrolled above the viewport edge.
    private int _anchorIndex;
    private double _anchorOffset;

    // The rendered window.
    private GridRow[] _rows = [];
    // The extras (Enrich) of the rows in view, found by row reference.
    private IReadOnlyDictionary<string, IReadOnlyList<object?>>? _extras;
    private Dictionary<object, int> _extraIndex = new(ReferenceEqualityComparer.Instance);
    private int _windowStart;
    private double _topSpacer;
    private double _bottomSpacer;
    private string? _windowStateKey;
    private int _scrollDirection;      // +1 down, -1 up, 0 unknown
    private string? _scrollSync;       // "top:seq" — applied by the JS shim in the same frame as the render that carries it
    private int _scrollSyncSeq;
    private int _fetchCount;
    private bool _loading;
    private bool _reloadQueued;
    private bool _forceReload;
    private CancellationTokenSource? _loadCts;

    private int _totalCount = -1;
    private bool _countExact = true;   // false when the source returned no RowCount and the total is an estimate
    private long? _unfilteredCount;
    private bool _unfilteredRequested;
    private int _pendingLoads;
    private string? _loadError;
    private long _lastLoadMs;

    private int _selectedRow = -1;
    private string? _selectedColumn;

    private GridColumnState<TItem>? _menuColumn;
    private bool _columnChooserOpen;

    private bool _hasRendered;

    internal IReadOnlyList<GridColumnState<TItem>> Columns => _columns;
    private IEnumerable<GridColumnState<TItem>> VisibleColumns => Authorized ? _columns.Where(c => c.IsVisible).OrderBy(c => c.Pinned ? 0 : 1) : [];
    private int VisibleColumnCount => _columns.Count(c => c.IsVisible);
    private double TableWidth => VisibleColumns.Sum(c => c.WidthPx);
    /// <inheritdoc />
    public bool HasActiveFilters => _filters.Count > 0 || _quickSearch is not null;

    /// <inheritdoc />
    public bool CanQuickSearch => Authorized && (_definition?.Schema.Capabilities.QuickSearch ?? false);

    /// <inheritdoc />
    public string QuickSearchText => _quickSearchInput;

    /// <inheritdoc />
    public bool IsLoading => _pendingLoads > 0;

    /// <inheritdoc />
    public event Action? Changed;

    /// <inheritdoc />
    public async Task SetQuickSearchAsync(string? text)
    {
        _quickSearchInput = text ?? string.Empty;
        await ReportQuickSearchAsync();
        await ApplyQuickSearchAsync();
    }

    /// <inheritdoc />
    public Task ClearFiltersAsync() => ClearAllFiltersAsync();
    private bool AnyMenuOpen => _menuColumn is not null || _columnChooserOpen;
    private string? EffectiveTitle => Title ?? _definition?.Schema.Title;

    /// <summary>Whether the user may see this grid. Until then not even its columns are shown.</summary>
    private bool Authorized => _definition is { RequiresAuthentication: false } || _context is not null;
    private ILogger Logger => _logger ??= LoggerFactory.CreateLogger("ServerGrid.Blazor");
    private ILogger? _logger;
    private bool HasValueLists => _definition?.Schema.Capabilities.ValueLists ?? false;

    // ---- definition & columns -------------------------------------------------------------------

    protected override void OnParametersSet()
    {
        Handle?.Attach(this);
        if ((Grid is null) == (Definition is null))
            throw new InvalidOperationException($"{nameof(ServerGrid<TItem>)} needs either a {nameof(Grid)} id or a {nameof(Definition)} (exactly one).");

        GridDefinition? definition = Definition;
        string? error = null;
        if (definition is null)
        {
            var registry = Services.GetService<IGridRegistry>()
                ?? throw new InvalidOperationException($"No {nameof(IGridRegistry)} is registered. Register grids with services.AddGrid(...), or pass a {nameof(Definition)}.");
            definition = registry.Find(Grid!);
            if (definition is null) error = $"There is no grid called '{Grid}'.";
        }
        if (definition?.RowType is { } rowType && !typeof(TItem).IsAssignableFrom(rowType))
            throw new InvalidOperationException($"Grid '{definition.Id}' produces {rowType.Name} rows, but TItem is {typeof(TItem).Name}.");

        // By value: a page that builds a new filter on every render must not reload on every render.
        var externalFilterKey = ExternalFilter?.ToKey();
        var externalFilterChanged = externalFilterKey != _externalFilterKey;
        _externalFilterKey = externalFilterKey;

        // A page-owned search text applies when the page changes it (not when it merely re-renders).
        var quickSearchChanged = QuickSearch != _quickSearchParameter;
        _quickSearchParameter = QuickSearch;

        if (ReferenceEquals(definition, _definition) && error == _definitionError)
        {
            if (externalFilterChanged && _definition is not null && _viewportKnown)
            {
                _unfilteredCount = null;
                _unfilteredRequested = false;
                _ = ReloadAsync(scrollToTop: true);
            }
            if (quickSearchChanged && _definition is not null)
            {
                _quickSearchInput = QuickSearch ?? string.Empty;
                _ = ApplyQuickSearchAsync();
            }
            return;
        }
        var replacing = _definition is not null;
        SetDefinition(definition, error);
        if (replacing && definition is not null && _viewportKnown) _ = ReloadAsync(scrollToTop: true);
    }

    /// <summary>Switches to another grid: rebuilds the columns from its schema and drops all view state.</summary>
    private void SetDefinition(GridDefinition? definition, string? error)
    {
        _definition = definition;
        _definitionError = error;
        _context = null;
        _loadCts?.Cancel();

        _columns.Clear();
        if (definition is not null)
        {
            foreach (var schemaColumn in definition.Schema.Columns.Where(c => !c.Auxiliary))
            {
                var column = new GridColumnState<TItem>(schemaColumn);
                column.Attach(_overrides.GetValueOrDefault(schemaColumn.Key));
                _columns.Add(column);
            }
            foreach (var pageColumn in _pageColumns) _columns.Add(GridColumnState<TItem>.ForPage(pageColumn, ++_pageColumnCount));
        }

        _sorts.Clear();
        _filters.Clear();
        // A new grid starts with the page's search text, if the page owns it.
        _quickSearchInput = QuickSearch ?? string.Empty;
        _quickSearch = SearchTerm(_quickSearchInput);
        _rows = [];
        _extras = null;
        _windowStart = 0;
        _windowStateKey = null;
        _anchorIndex = 0;
        _anchorOffset = 0;
        _totalCount = definition is null ? 0 : -1;
        _countExact = true;
        _unfilteredCount = null;
        _unfilteredRequested = false;
        _loadError = null;
        _selectedRow = -1;
        _selectedColumn = null;
        CloseMenus();
    }

    internal void RegisterOverride(GridColumn<TItem> columnOverride)
    {
        if (columnOverride.IsPageOnly)
        {
            _pageColumns.Add(columnOverride);
            if (_definition is not null) _columns.Add(GridColumnState<TItem>.ForPage(columnOverride, ++_pageColumnCount));
            if (_hasRendered) StateHasChanged();
            return;
        }
        var column = FindColumnForOverride(columnOverride.ResolvedKey);
        var key = column?.Key ?? columnOverride.ResolvedKey;
        if (_overrides.TryGetValue(key, out var existing) && !ReferenceEquals(existing, columnOverride))
            throw new InvalidOperationException($"Column '{key}' has more than one GridColumn override.");
        _overrides[key] = columnOverride;
        column?.Attach(columnOverride);
        if (_hasRendered) StateHasChanged();
    }

    internal void OverrideChanged(GridColumn<TItem> columnOverride, bool widthChanged, bool visibleChanged)
    {
        var column = columnOverride.IsPageOnly
            ? _columns.FirstOrDefault(c => ReferenceEquals(c.Override, columnOverride))
            : FindColumnForOverride(columnOverride.ResolvedKey);
        if (column is null) return;
        if (widthChanged) column.ResetWidth();
        if (visibleChanged) column.ResetVisibility();
    }

    internal void UnregisterOverride(GridColumn<TItem> columnOverride)
    {
        if (_pageColumns.Remove(columnOverride))
        {
            _columns.RemoveAll(c => ReferenceEquals(c.Override, columnOverride));
            if (_hasRendered) StateHasChanged();
            return;
        }
        var entry = _overrides.FirstOrDefault(kv => ReferenceEquals(kv.Value, columnOverride));
        if (entry.Key is null) return;
        _overrides.Remove(entry.Key);
        var column = _columns.FirstOrDefault(c => ReferenceEquals(c.Override, columnOverride));
        column?.Attach(null);
        if (_hasRendered) StateHasChanged();
    }

    /// <summary>The schema column an override applies to (exact key, else case-insensitive). Throws for unknown keys.</summary>
    private GridColumnState<TItem>? FindColumnForOverride(string key)
    {
        if (_definition is null) return null; // unknown grid: the grid shows an error instead
        return _columns.FirstOrDefault(c => c.Key == key)
            ?? _columns.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(
                $"GridColumn override '{key}' does not match any column of grid '{_definition.Id}'. " +
                $"Columns: {string.Join(", ", _columns.Select(c => c.Key))}.");
    }

    /// <summary>Visible columns in display order (frozen first), with the sticky offsets of frozen columns updated.</summary>
    private List<GridColumnState<TItem>> LayoutColumns()
    {
        var visible = VisibleColumns.ToList();
        var left = 0.0;
        foreach (var column in visible)
        {
            if (!column.Pinned) break;
            column.PinnedLeft = left;
            left += column.WidthPx;
        }
        return visible;
    }

    // ---- lifecycle ------------------------------------------------------------------------------

    /// <summary>Called by <see cref="Defer"/> during the first render, once every column override has registered.</summary>
    private void OnColumnsReady()
    {
        if (_viewportKnown || _definition is null || _columns.Count == 0) return;
        // Provisional viewport: rows land in the first render batches, before the browser has even loaded the shim.
        _clientHeight = InitialVisibleRows * (double)RowHeight;
        _viewportKnown = true;
        _ = RequestWindowAsync(force: true);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        _hasRendered = true;
        Changed?.Invoke(); // parts placed outside the grid show its new state
        if (!firstRender) return;
        _bridge = DotNetObjectReference.Create(new ViewportBridge(OnViewportChangedAsync, OnColumnResized));
        _module = await JS.InvokeAsync<IJSObjectReference>("import", ModulePath);
        _scroller = await _module.InvokeAsync<IJSObjectReference>("attach", _viewportElement, _bridge);
    }

    public async ValueTask DisposeAsync()
    {
        Handle?.Detach(this);
        _disposed.Cancel();
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        _loadCts?.Cancel();
        try
        {
            if (_scroller is not null) await _scroller.InvokeVoidAsync("dispose");
            if (_scroller is not null) await _scroller.DisposeAsync();
            if (_module is not null) await _module.DisposeAsync();
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        _bridge?.Dispose();
        _disposed.Dispose();
    }

    // ---- virtual scrolling ----------------------------------------------------------------------
    //
    // The browser owns scrolling. The server renders a window of rows (visible + overscan) and only replaces it
    // when the visible area gets within FetchMargin rows of the window's edge, so ordinary wheel scrolling is
    // handled natively with no round trip at all. Above the browser height cap (IsScaled) the scrollbar is
    // proportional; the row at the top of the viewport (the "anchor") is tracked from wheel deltas and the
    // scrollbar is re-synced to it only when a window is replaced.

    private double TotalHeight => Math.Max(0, _totalCount) * (double)RowHeight;
    private double VirtualHeight => Math.Min(TotalHeight, MaxScrollHeight);
    private bool IsScaled => TotalHeight > MaxScrollHeight;
    private int VisibleRowCount => (int)Math.Ceiling(Math.Max(_clientHeight, RowHeight) / RowHeight) + 1;
    private int MaxAnchor => Math.Max(0, _totalCount - VisibleRowCount + 1);
    private double MaxScrollTop => Math.Max(0, VirtualHeight - _clientHeight);

    private Task OnViewportChangedAsync(double scrollTop, double clientHeight, double delta, bool relative)
    {
        var heightChanged = Math.Abs(clientHeight - _clientHeight) > 0.5;
        var previousAnchor = _anchorIndex;
        _scrollTop = scrollTop;
        _clientHeight = clientHeight;
        _viewportKnown = true;

        if (_totalCount >= 0)
        {
            if (!IsScaled)
            {
                _anchorIndex = (int)Math.Floor(scrollTop / RowHeight);
                _anchorOffset = scrollTop - _anchorIndex * (double)RowHeight;
            }
            else if (relative && !heightChanged)
            {
                // Wheel / keyboard: move the anchor by exactly the pixels the user scrolled, so rows glide 1:1.
                var pixels = _anchorOffset + delta;
                var rowsMoved = (int)Math.Floor(pixels / RowHeight);
                _anchorIndex = Math.Clamp(_anchorIndex + rowsMoved, 0, MaxAnchor);
                _anchorOffset = _anchorIndex is 0 && pixels < 0 ? 0 : pixels - rowsMoved * (double)RowHeight;
            }
            else
            {
                // Scrollbar drag: the thumb position maps proportionally onto the whole row range.
                var fraction = MaxScrollTop <= 0 ? 0 : Math.Clamp(scrollTop / MaxScrollTop, 0, 1);
                _anchorIndex = (int)Math.Round(fraction * MaxAnchor);
                _anchorOffset = 0;
            }
        }

        if (_anchorIndex != previousAnchor) _scrollDirection = _anchorIndex > previousAnchor ? 1 : -1;
        else if (delta != 0) _scrollDirection = delta > 0 ? 1 : -1;

        return RequestWindowAsync(force: false);
    }

    /// <summary>Loads the row window for the current anchor. Calls are coalesced: while a load is running, the newest request wins.</summary>
    private async Task RequestWindowAsync(bool force)
    {
        _forceReload |= force;
        if (_loading)
        {
            _reloadQueued = true;
            return;
        }
        _loading = true;
        try
        {
            do
            {
                _reloadQueued = false;
                var forceThis = _forceReload;
                _forceReload = false;
                await LoadWindowAsync(forceThis);
            }
            while (_reloadQueued);
            await LoadUnfilteredCountAsync();
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>True when the visible rows are outside, or about to leave, the rendered window.</summary>
    private bool NeedsNewWindow()
    {
        if (_rows.Length == 0) return _totalCount != 0;
        var windowEnd = _windowStart + _rows.Length - 1;
        var visibleEnd = _anchorIndex + VisibleRowCount - 1;
        if (_anchorIndex < _windowStart || visibleEnd > windowEnd) return true;
        if (_windowStart > 0 && _anchorIndex - _windowStart < FetchMargin) return true;
        if (windowEnd < _totalCount - 1 && windowEnd - visibleEnd < FetchMargin) return true;
        return false;
    }

    private async Task LoadWindowAsync(bool force)
    {
        if (!_viewportKnown || _definition is not { } definition) return;

        var view = BuildQuery();
        var stateKey = view.ViewKey() + "||" + view.SortKey();
        var stateChanged = stateKey != _windowStateKey;
        if (!force && !stateChanged && !NeedsNewWindow())
            return; // still inside the rendered runway: the browser scrolls natively, nothing to do

        // Bias the window towards the direction of travel.
        var above = _scrollDirection < 0 ? OverscanCount : OverscanBehind;
        var below = _scrollDirection < 0 ? OverscanBehind : OverscanCount;
        var spare = definition.Limits.MaxBlockSize - VisibleRowCount;
        if (above + below > spare) // a tall viewport or a low limit: keep the visible rows, shorten the runway
        {
            spare = Math.Max(0, spare);
            above = Math.Min(above, spare / 2);
            below = spare - above;
        }
        var start = Math.Max(0, _anchorIndex - above);
        var count = above + VisibleRowCount + below;

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        var cts = _loadCts = CancellationTokenSource.CreateLinkedTokenSource(_disposed.Token);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _pendingLoads++;
        _fetchCount++;
        try
        {
            var context = await GetContextAsync();
            var result = await definition.GetRowsAsync(view with { StartRow = start, EndRow = start + count }, context, cts.Token);
            if (cts.IsCancellationRequested || !ReferenceEquals(definition, _definition)) return;

            var items = result.Rows ?? [];
            UpdateTotal(result.RowCount, start, count, items.Count, stateChanged);
            if (!HasActiveFilters && _countExact) _unfilteredCount = _totalCount;
            _loadError = null;
            _lastLoadMs = watch.ElapsedMilliseconds;

            if (_anchorIndex > MaxAnchor)
            {
                // The view shrank (e.g. a filter was applied) and the anchor fell off the end; pull it back and refetch.
                _anchorIndex = MaxAnchor;
                _anchorOffset = 0;
                _windowStateKey = null;
                _reloadQueued = true;
                return;
            }

            var rows = new GridRow[items.Count];
            for (var i = 0; i < rows.Length; i++) rows[i] = new GridRow(start + i, items[i]);
            _rows = rows;
            _extras = result.Extras;
            _extraIndex = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            if (_extras is not null)
                for (var i = 0; i < items.Count; i++) _extraIndex.TryAdd(items[i], i);
            _windowStart = start;
            _windowStateKey = stateKey;
            PositionWindow();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Bad filter values, no access, data-source failures: report them, never crash the circuit.
            _loadError = GridErrors.ForUser(ex, Logger, definition.Id);
            _rows = [];
            _extras = null;
            _totalCount = 0;
            _windowStateKey = null;
            if (OnLoadError.HasDelegate) await OnLoadError.InvokeAsync(ex);
        }
        finally
        {
            _pendingLoads--;
            if (!_disposed.IsCancellationRequested) StateHasChanged();
        }
    }

    /// <summary>
    /// Sets the total row count. When the source does not report one, the total is what has been seen so far, plus one
    /// more block while blocks keep coming back full, so the scrollbar grows as the user scrolls.
    /// </summary>
    private void UpdateTotal(long? rowCount, int start, int requested, int received, bool stateChanged)
    {
        if (rowCount is { } n)
        {
            _totalCount = (int)Math.Min(n, int.MaxValue);
            _countExact = true;
            return;
        }
        var seen = start + received;
        if (received < requested)
        {
            _totalCount = seen;
            _countExact = true;
            return;
        }
        _totalCount = Math.Max(seen + requested, stateChanged ? 0 : _totalCount);
        _countExact = false;
    }

    /// <summary>
    /// The total for "n of N rows (filtered)": the rows the page's external filter leaves, before the grid's own filters
    /// and search. It is fetched (count-only) at most once per external filter, and only if the first load without the
    /// grid's filters did not already provide it.
    /// </summary>
    private async Task LoadUnfilteredCountAsync()
    {
        if (_unfilteredCount is not null || _unfilteredRequested || !HasActiveFilters || _definition is not { } definition) return;
        _unfilteredRequested = true;
        try
        {
            var context = await GetContextAsync();
            var result = await definition.GetRowsAsync(new GridQuery { StartRow = 0, EndRow = 0, Filter = ExternalFilter }, context, _disposed.Token);
            if (!ReferenceEquals(definition, _definition)) return;
            _unfilteredCount = result.RowCount;
            StateHasChanged();
        }
        catch (OperationCanceledException) { }
        catch (Exception)
        {
            // Only cosmetic: the status bar then shows the filtered count without "of N".
        }
    }

    /// <summary>
    /// Computes the spacer heights around the rendered rows. In scaled mode the window is placed so the anchor row
    /// stays exactly where the user sees it, and the scrollbar is re-synced to the anchor's proportional position in
    /// the same frame (see <see cref="RequestScrollSync"/>), so replacing a window never causes a visible jump.
    /// </summary>
    private void PositionWindow()
    {
        var rowsHeight = _rows.Length * (double)RowHeight;
        if (!IsScaled)
        {
            _topSpacer = _windowStart * (double)RowHeight;
            _bottomSpacer = Math.Max(0, TotalHeight - _topSpacer - rowsHeight);
            return;
        }

        var target = MaxAnchor <= 0 ? 0 : Math.Clamp((double)_anchorIndex / MaxAnchor * MaxScrollTop + _anchorOffset, 0, MaxScrollTop);
        var overscanBefore = _anchorIndex - _windowStart;
        _topSpacer = Math.Max(0, target - _anchorOffset - overscanBefore * (double)RowHeight);
        _topSpacer = Math.Min(_topSpacer, Math.Max(0, VirtualHeight - rowsHeight));
        _bottomSpacer = Math.Max(0, VirtualHeight - _topSpacer - rowsHeight);
        RequestScrollSync(target);
    }

    /// <summary>
    /// Asks the browser to set scrollTop. The value travels as a data attribute in the next render batch; the JS shim
    /// applies it from a MutationObserver, i.e. after the whole batch (new spacers and rows) is in the DOM and before
    /// the next paint, so scroll position and content always change together.
    /// </summary>
    private void RequestScrollSync(double top)
    {
        _scrollTop = top;
        _scrollSync = FormattableString.Invariant($"{top:0.##}:{++_scrollSyncSeq}");
    }

    /// <summary>Scrolls so that <paramref name="rowIndex"/> is visible (public so hosts can implement "go to row").</summary>
    public async Task ScrollToRowAsync(int rowIndex)
    {
        if (_totalCount <= 0) return;
        rowIndex = Math.Clamp(rowIndex, 0, _totalCount - 1);
        var visible = Math.Max(1, (int)Math.Floor(_clientHeight / RowHeight));
        var lastVisible = _anchorIndex + visible - 1 - (_anchorOffset > 0 ? 1 : 0);

        if (rowIndex < _anchorIndex) { _anchorIndex = rowIndex; _anchorOffset = 0; _scrollDirection = -1; }
        else if (rowIndex > lastVisible) { _anchorIndex = Math.Min(MaxAnchor, rowIndex - visible + 1); _anchorOffset = Math.Max(0, visible * RowHeight - _clientHeight); _scrollDirection = 1; }
        else return;

        await RequestWindowAsync(force: false);
        // Position of the anchor row inside the rendered table, valid in both scaled and unscaled mode.
        RequestScrollSync(_topSpacer + (_anchorIndex - _windowStart) * (double)RowHeight + _anchorOffset);
        StateHasChanged();
    }

    // ---- data -----------------------------------------------------------------------------------

    /// <summary>The page's external filter AND the grid's column filters.</summary>
    private GridFilter? CurrentFilter() => GridFilter.All([ExternalFilter, .. _filters.Values]);

    /// <summary>The current view (filter, quick search, sort); the caller sets the row range.</summary>
    private GridQuery BuildQuery() => new()
    {
        Filter = CurrentFilter(),
        QuickSearch = _quickSearch,
        Sort = _sorts.ToList(),
    };

    /// <summary>
    /// The caller's context, once the grid's <c>RequireAuthorization</c> policy allows them (the same rule as the HTTP
    /// endpoints: any policy needs a signed-in user, a named one must also succeed).
    /// </summary>
    private async ValueTask<GridContext> GetContextAsync()
    {
        if (_context is not null) return _context;
        var definition = _definition!;
        var user = AuthenticationState is null
            ? new ClaimsPrincipal(new ClaimsIdentity())
            : (await AuthenticationState).User;
        if (definition.RequiresAuthentication)
        {
            if (user.Identity?.IsAuthenticated != true)
                throw new UnauthorizedAccessException("Sign in to see this grid.");
            if (definition.AuthorizationPolicy is { } policy)
            {
                var authorization = Services.GetService<IAuthorizationService>()
                    ?? throw new InvalidOperationException($"Grid '{definition.Id}' requires the '{policy}' policy, but authorization is not registered (services.AddAuthorization()).");
                if (!(await authorization.AuthorizeAsync(user, policy)).Succeeded)
                    throw new UnauthorizedAccessException("You do not have access to this grid.");
            }
        }
        return _context ??= definition.CreateContext(Services, user);
    }

    /// <summary>
    /// One of the grid's extras (<c>Enrich</c>) for a row in view, e.g. the actions a workflow item allows, read in a
    /// <c>CellTemplate</c> through a reference to the grid: <c>_grid.Extra&lt;string[]&gt;(context, "actions")</c>.
    /// Default when the row is no longer in view or the value is not a <typeparamref name="TValue"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The grid has no extra called <paramref name="name"/>.</exception>
    public TValue? Extra<TValue>(TItem row, string name)
    {
        if (_definition is { } definition && !definition.Schema.Extras.Contains(name))
            throw new InvalidOperationException(
                $"Grid '{definition.Id}' has no extra '{name}'. " +
                (definition.Schema.Extras.Count == 0 ? "Add one with Enrich(...) in its configuration." : $"Extras: {string.Join(", ", definition.Schema.Extras)}."));
        if (row is null || _extras is null || !_extras.TryGetValue(name, out var values) || !_extraIndex.TryGetValue(row, out var index))
            return default;
        return values[index] is TValue value ? value : default;
    }

    /// <summary>
    /// Re-queries the data source, e.g. after the underlying data changed. Keeps filters, sorting and (unless
    /// <paramref name="scrollToTop"/>) the scroll position.
    /// </summary>
    public Task RefreshAsync(bool scrollToTop = false)
    {
        _unfilteredCount = null;
        _unfilteredRequested = false;
        return ReloadAsync(scrollToTop);
    }

    /// <summary>Re-queries after a filter/sort/search change. Filters scroll back to the top; sorts keep the scroll position.</summary>
    private Task ReloadAsync(bool scrollToTop = false)
    {
        _loadCts?.Cancel(); // the running load is for the old view: stop it instead of waiting for it
        _selectedRow = -1;
        if (scrollToTop)
        {
            _anchorIndex = 0;
            _anchorOffset = 0;
            _scrollDirection = 0;
            RequestScrollSync(0);
        }
        StateHasChanged();
        return RequestWindowAsync(force: true);
    }

    private async ValueTask<GridValuesResult> LoadValuesAsync(string columnKey, string? search, CancellationToken cancellationToken)
    {
        var definition = _definition ?? throw new InvalidOperationException("The grid has no definition.");
        var context = await GetContextAsync();
        var query = new GridValuesQuery
        {
            Column = columnKey,
            // What the other columns' filters leave, like Excel. The source would drop every condition on this
            // column, the page's own too, so the grid's own filter is left out here and the page's kept.
            Filter = GridFilter.All([ExternalFilter, .. _filters.Where(f => f.Key != columnKey).Select(f => f.Value)]),
            IncludeOwnFilter = true,
            QuickSearch = _quickSearch,
            Search = search,
            Limit = MaxFilterValues,
        };
        return await definition.GetValuesAsync(query, context, cancellationToken);
    }

    // ---- sorting --------------------------------------------------------------------------------

    private Task OnHeaderClickAsync(GridColumnState<TItem> column, MouseEventArgs e)
    {
        if (!column.Sortable) return Task.CompletedTask;
        var key = column.Key;
        var index = _sorts.FindIndex(s => s.Column == key);

        if (e.ShiftKey)
        {
            // Multi-column sort: asc -> desc -> removed, without touching other sort keys.
            if (index < 0) _sorts.Add(new GridSort(key));
            else if (!_sorts[index].Descending) _sorts[index] = new GridSort(key, SortDirection.Desc);
            else _sorts.RemoveAt(index);
        }
        else if (index >= 0 && _sorts.Count == 1)
        {
            if (!_sorts[0].Descending) _sorts[0] = new GridSort(key, SortDirection.Desc);
            else _sorts.Clear();
        }
        else
        {
            _sorts.Clear();
            _sorts.Add(new GridSort(key));
        }
        return ReloadAsync();
    }

    private Task SortByAsync(GridColumnState<TItem> column, bool descending)
    {
        _sorts.Clear();
        _sorts.Add(new GridSort(column.Key, descending ? SortDirection.Desc : SortDirection.Asc));
        CloseMenus();
        return ReloadAsync();
    }

    private Task ClearSortAsync()
    {
        _sorts.Clear();
        return ReloadAsync();
    }

    private int SortIndexOf(GridColumnState<TItem> column) => _sorts.FindIndex(s => s.Column == column.Key);

    // ---- filtering ------------------------------------------------------------------------------

    private GridFilter? GetFilter(string columnKey) => _filters.GetValueOrDefault(columnKey);
    private bool IsFiltered(GridColumnState<TItem> column) => _filters.ContainsKey(column.Key);

    /// <summary>
    /// Applies one column's filter from its menu. The filter is validated against the schema first (operands are
    /// converted to the column type), so a bad value is reported in the menu instead of failing the next fetch.
    /// </summary>
    private async Task<string?> ApplyFilterAsync(string columnKey, GridFilter? filter)
    {
        if (filter is null)
        {
            _filters.Remove(columnKey);
        }
        else
        {
            try
            {
                _definition!.NormalizeFilter(filter);
            }
            catch (GridQueryException ex)
            {
                return ex.Message;
            }
            _filters[columnKey] = filter;
        }
        CloseMenus();
        await ReloadAsync(scrollToTop: true);
        return null;
    }

    private Task ClearFilterAsync(string columnKey)
    {
        _filters.Remove(columnKey);
        return ReloadAsync(scrollToTop: true);
    }

    private async Task ClearAllFiltersAsync()
    {
        _filters.Clear();
        _quickSearch = null;
        _searchDebounce?.Cancel();
        if (_quickSearchInput.Length > 0)
        {
            _quickSearchInput = string.Empty;
            await ReportQuickSearchAsync();
        }
        await ReloadAsync(scrollToTop: true);
    }

    /// <summary>Tells a page that owns the search text about a change the grid made.</summary>
    private Task ReportQuickSearchAsync()
    {
        if (!QuickSearchChanged.HasDelegate) return Task.CompletedTask;
        var value = _quickSearchInput.Length == 0 ? null : _quickSearchInput;
        _quickSearchParameter = value; // the page's echo of it is not a change of its own
        return QuickSearchChanged.InvokeAsync(value);
    }

    private static string? SearchTerm(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>Searches for <see cref="_quickSearchInput"/> once typing pauses.</summary>
    private async Task ApplyQuickSearchAsync()
    {
        _searchDebounce?.Cancel();
        _searchDebounce?.Dispose();
        var cts = _searchDebounce = new CancellationTokenSource();
        try
        {
            await Task.Delay(300, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        var term = SearchTerm(_quickSearchInput);
        if (term == _quickSearch) return;
        _quickSearch = term;
        if (_viewportKnown) await ReloadAsync(scrollToTop: true); // otherwise the first load picks it up
    }

    private string DescribeFilter(GridColumnState<TItem>? column, GridFilter filter)
    {
        Func<object?, string> format = column is null ? v => Convert.ToString(v, CultureInfo.CurrentCulture) ?? "" : column.FormatValue;
        var (condition, set) = ColumnFilters.Split(filter);
        var parts = new List<string>();
        if (condition is not null)
        {
            var text = FilterOperators.Describe(condition.Operator);
            if (FilterOperators.NeedsOneOperand(condition.Operator)) text += $" \"{condition.Value}\"";
            if (FilterOperators.NeedsTwoOperands(condition.Operator)) text += $" and \"{condition.Value2}\"";
            parts.Add(text);
        }
        if (set is { Exclude: false })
            parts.Add(set.Values.Count switch
            {
                1 => $"is {FormatSetValue(set.Values[0], format)}",
                <= 3 => "is " + string.Join(" or ", set.Values.Select(v => FormatSetValue(v, format))),
                var n => $"{n} values selected",
            });
        else if (set is { Exclude: true })
            parts.Add(set.Values.Count == 1
                ? $"is not {FormatSetValue(set.Values[0], format)}"
                : $"{set.Values.Count} values excluded");
        return string.Join(", ", parts);
    }

    private static string FormatSetValue(object? value, Func<object?, string> format) =>
        value is null || (value is string s && s.Length == 0) ? "(Blanks)" : $"\"{format(value)}\"";

    // ---- menus ----------------------------------------------------------------------------------

    private void ToggleFilterMenu(GridColumnState<TItem> column)
    {
        _columnChooserOpen = false;
        _menuColumn = ReferenceEquals(_menuColumn, column) ? null : column;
    }

    private void ToggleColumnChooser()
    {
        _menuColumn = null;
        _columnChooserOpen = !_columnChooserOpen;
    }

    private void CloseMenus()
    {
        _menuColumn = null;
        _columnChooserOpen = false;
    }

    private void ToggleColumnVisible(GridColumnState<TItem> column)
    {
        if (column.IsVisible && VisibleColumnCount == 1) return;
        column.IsVisible = !column.IsVisible;
    }

    private void HideColumn(GridColumnState<TItem> column)
    {
        if (VisibleColumnCount > 1) column.IsVisible = false;
        CloseMenus();
    }

    private void ShowAllColumns()
    {
        foreach (var c in _columns) c.IsVisible = true;
    }

    /// <summary>Menus on the last couple of columns open to the left so they are not clipped by the viewport.</summary>
    private bool IsNearRightEdge(GridColumnState<TItem> column)
    {
        var visible = VisibleColumns.ToList();
        var index = visible.IndexOf(column);
        if (index < 0) return false;
        var remaining = visible.Skip(index + 1).Sum(c => c.WidthPx);
        return remaining < 200;
    }

    // ---- column resize (drag tracked in the JS shim; only the final width reaches the server) ----

    private void OnColumnResized(string columnKey, double width)
    {
        var column = _columns.FirstOrDefault(c => c.Key == columnKey);
        if (column is null) return;
        column.WidthPx = Math.Clamp(width, 40, 2000);
        StateHasChanged();
    }

    // ---- selection & keyboard -------------------------------------------------------------------

    private Task SelectCellAsync(GridRow row, GridColumnState<TItem> column)
    {
        _selectedRow = row.Index;
        _selectedColumn = column.Key;
        return OnRowClick.HasDelegate ? OnRowClick.InvokeAsync(AsItem(row.Row)) : Task.CompletedTask;
    }

    private Task OnKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
        {
            CloseMenus();
            return Task.CompletedTask;
        }
        if (_totalCount <= 0) return Task.CompletedTask;
        if (_selectedRow < 0)
        {
            _selectedRow = Math.Clamp(_anchorIndex, 0, _totalCount - 1);
            _selectedColumn ??= VisibleColumns.FirstOrDefault()?.Key;
            return Task.CompletedTask;
        }

        var visible = VisibleColumns.ToList();
        var colIndex = visible.FindIndex(c => c.Key == _selectedColumn);
        switch (e.Key)
        {
            case "ArrowDown": _selectedRow = Math.Min(_totalCount - 1, _selectedRow + 1); break;
            case "ArrowUp": _selectedRow = Math.Max(0, _selectedRow - 1); break;
            case "ArrowRight": if (colIndex < visible.Count - 1) _selectedColumn = visible[colIndex + 1].Key; break;
            case "ArrowLeft": if (colIndex > 0) _selectedColumn = visible[colIndex - 1].Key; break;
            case "Home": if (e.CtrlKey) _selectedRow = 0; else if (visible.Count > 0) _selectedColumn = visible[0].Key; break;
            case "End": if (e.CtrlKey) _selectedRow = _totalCount - 1; else if (visible.Count > 0) _selectedColumn = visible[^1].Key; break;
            case "PageDown": _selectedRow = Math.Min(_totalCount - 1, _selectedRow + Math.Max(1, VisibleRowCount - 2)); break;
            case "PageUp": _selectedRow = Math.Max(0, _selectedRow - Math.Max(1, VisibleRowCount - 2)); break;
            default: return Task.CompletedTask;
        }
        return ScrollToRowAsync(_selectedRow);
    }

    private bool IsSelected(GridRow row, GridColumnState<TItem> column) =>
        row.Index == _selectedRow && column.Key == _selectedColumn;

    // ---- rows & cells ---------------------------------------------------------------------------

    private object? CellValue(GridRow row, GridColumnState<TItem> column) =>
        column.IsPageOnly ? null : _definition!.RowAccessor.GetValue(row.Row, column.Key);

    /// <summary>The cell's link: the column's template with <c>{key}</c> placeholders filled from the row. Null when a value is missing.</summary>
    private string? LinkFor(GridRow row, string template)
    {
        var missing = false;
        var href = System.Text.RegularExpressions.Regex.Replace(template, @"\{([^{}]+)\}", m =>
        {
            var value = _definition!.RowAccessor.GetValue(row.Row, m.Groups[1].Value);
            if (value is null) { missing = true; return ""; }
            return Uri.EscapeDataString(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "");
        });
        return missing ? null : href;
    }

    private TItem AsItem(object row) => row is TItem item
        ? item
        : throw new InvalidOperationException(
            $"Grid '{_definition?.Id}' returned a row of type {row.GetType().Name}, which is not {typeof(TItem).Name}. Set TItem to the row type its data source produces.");

    /// <summary>Render key: the row's key value (the row object itself only before the schema has loaded, or for a null key).</summary>
    private object RowKeyFor(GridRow row) =>
        _definition is null ? row.Row : _definition.RowAccessor.GetValue(row.Row, _definition.Schema.RowKey) ?? row.Row;

    // ---- helpers --------------------------------------------------------------------------------

    private static string Px(double value) => value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    private static string HeaderStyle(GridColumnState<TItem> column) =>
        "width:" + Px(column.WidthPx) + (column.Pinned ? ";left:" + Px(column.PinnedLeft) : "");

    private static string? PinnedStyle(GridColumnState<TItem> column) => column.Pinned ? "left:" + Px(column.PinnedLeft) : null;

    private static string AlignClass(GridColumnState<TItem> column) => column.Align switch
    {
        GridAlign.Right => "sg-align-right",
        GridAlign.Center => "sg-align-center",
        _ => "sg-align-left",
    };

    private string DiagnosticsText =>
        $"anchor {_anchorIndex:N0}+{_anchorOffset:0}px · window {_windowStart:N0}–{(_windowStart + _rows.Length - 1):N0} ({_rows.Length}) · dir {_scrollDirection} · {(IsScaled ? "scaled" : "1:1")} · scrollTop {_scrollTop:N0}";

    /// <inheritdoc />
    public string StatusText
    {
        get
        {
            if (_definitionError is not null) return string.Empty; // shown in the grid body
            if (_loadError is not null) return "Could not load rows";
            if (_totalCount < 0) return "Loading…";
            var rows = _totalCount.ToString("N0", CultureInfo.CurrentCulture) + (_countExact ? "" : "+");
            if (HasActiveFilters && _unfilteredCount is { } all && all != _totalCount)
                return $"{rows} of {all.ToString("N0", CultureInfo.CurrentCulture)} rows (filtered)";
            return $"{rows} rows";
        }
    }

    /// <summary>A row handed to the virtualised renderer, carrying its absolute index in the filtered/sorted view.</summary>
    private readonly record struct GridRow(int Index, object Row);
}
