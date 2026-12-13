namespace ServerGrid;

/// <summary>
/// Base class for a hand-written data source: a stored procedure, a REST API, a search engine, anything the built-in
/// sources cannot query. Override <see cref="GetRowsAsync(GridRowsRequest, GridContext, CancellationToken)"/>, and the
/// optional operations your source supports, then declare them in <see cref="Capabilities"/>. Use it with
/// <c>FromAdapter&lt;TAdapter&gt;()</c>; the grid's columns are declared on the builder as for any other grid.
/// </summary>
/// <remarks>
/// <para>
/// Requests arrive validated: column keys exist and allow the operation, filter values have the column's type, and
/// anything not in <see cref="Capabilities"/> (or not allowed on a column) is rejected before your code runs. Group
/// keys are already folded into <see cref="GridRowsRequest.Filter"/>, so a leaf-row request inside a group is an
/// ordinary filtered request.
/// </para>
/// <para>
/// The filter may still hold things your source cannot express (an OR, an operator it lacks). Throw
/// <see cref="GridQueryException"/> or <see cref="NotSupportedException"/> with a message for the user: the client gets a
/// 400 with that message (the Blazor grid shows it), not a server error.
/// </para>
/// <para>
/// Adapters are shared by every request (singletons, constructed once per grid with dependency injection), so they
/// must be thread-safe; use <see cref="GridContext.Services"/> for per-request services.
/// </para>
/// </remarks>
/// <example>
/// A source that takes one criterion per field, such as a REST API's query parameters:
/// <code>
/// public sealed class ProductApiAdapter(ProductApi api) : GridAdapter&lt;Product&gt;
/// {
///     public override GridCapabilities Capabilities =&gt; GridCapabilities.RowsOnly with { QuickSearch = true };
///
///     protected override async ValueTask&lt;GridPage&lt;Product&gt;&gt; GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken)
///     {
///         var query = new ProductQuery { Text = request.QuickSearch, Skip = request.Skip, Take = request.Take };
///         foreach (var term in GridFilter.AndTerms(request.Filter))
///         {
///             switch (term)
///             {
///                 case ConditionFilter { Column: "category", Operator: FilterOperator.EqualTo, Value: string category }:
///                     query.Category = category;
///                     break;
///                 case ConditionFilter { Column: "price", Operator: FilterOperator.LessThanOrEqual, Value: decimal maxPrice }:
///                     query.MaxPrice = maxPrice;
///                     break;
///                 default:
///                     throw Unsupported(term);
///             }
///         }
///         var page = await api.SearchAsync(query, cancellationToken);
///         return new(page.Items, page.Total);
///     }
/// }
/// </code>
/// </example>
public abstract class GridAdapter<T> : IGridDataSource
{
    private GridColumnMap<T>? _columns;

    /// <summary>
    /// What the source supports beyond rows. Defaults to <see cref="GridCapabilities.RowsOnly"/>: no grouping,
    /// aggregation, value lists or quick search. Declaring grouping or value lists requires overriding
    /// <see cref="GetGroupsAsync"/> or <see cref="GetValuesAsync(GridValuesRequest, GridContext, CancellationToken)"/>.
    /// </summary>
    public virtual GridCapabilities Capabilities => GridCapabilities.RowsOnly;

    /// <summary>
    /// True when <see cref="GetRowsAsync(GridRowsRequest, GridContext, CancellationToken)"/> can return every row in
    /// one call (<see cref="GridRowsRequest.Take"/> = <see cref="int.MaxValue"/>), which a memory cache needs. False
    /// by default, so <c>WithMemoryCache()</c> on the grid is an error rather than a request for everything.
    /// </summary>
    public virtual bool CanLoadAll => false;

    /// <summary>The grid's columns, for mapping column keys to your source's fields. Set when the grid is built.</summary>
    protected GridColumnMap<T> Columns => _columns ?? throw new InvalidOperationException("The adapter is not attached to a grid yet.");

    /// <summary>
    /// An exception for a filter term your source cannot express, with a message for the user, e.g. <c>This grid
    /// cannot filter Notional with "is greater than".</c> Throw it as the last case when translating filters; the
    /// client gets a 400 with the message.
    /// </summary>
    protected NotSupportedException Unsupported(GridFilter term) => term switch
    {
        ConditionFilter c => new($"This grid cannot filter {HeaderOf(c.Column)} with \"{FilterOperators.Describe(c.Operator)}\"."),
        SetFilter s => new($"This grid cannot filter {HeaderOf(s.Column)} by a list of values."),
        _ => new("This grid cannot combine filters with OR."),
    };

    private string HeaderOf(string column) =>
        _columns is not null && _columns.Contains(column) ? _columns[column].Schema.Header ?? column : column;

    /// <summary>
    /// One block of leaf rows. Return <see cref="GridPage{T}.Total"/> when the source reports it cheaply; otherwise
    /// leave it null and the total is taken from <see cref="CountAsync"/>, or worked out from a short last block.
    /// Return fewer rows than <see cref="GridRowsRequest.Take"/> only at the end of the data: a short block tells the
    /// grid there are no more rows. <see cref="GridRowsRequest.Sort"/> is what the user chose: add your own tie-breaker (e.g. the row key) if your
    /// source does not page in a stable order. Ranking quick-search matches, when there is no sort, is up to you.
    /// </summary>
    protected abstract ValueTask<GridPage<T>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken);

    /// <summary>
    /// The number of rows matching <paramref name="request"/> (ignore its paging), when <see cref="GetRowsAsync(GridRowsRequest, GridContext, CancellationToken)"/>
    /// returned no total. Return null when unknown: the grid then scrolls on until a block comes back short.
    /// </summary>
    protected virtual ValueTask<long?> CountAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken) => default;

    /// <summary>
    /// Every group at one level: one row per distinct value of <see cref="GridGroupsRequest.Column"/> among the rows
    /// matching the filter (null for blanks), with the number of rows and the requested aggregates. The grid sorts
    /// and pages the groups. Required when <see cref="Capabilities"/> includes grouping.
    /// </summary>
    protected virtual ValueTask<IReadOnlyList<GridGroupRow>> GetGroupsAsync(GridGroupsRequest request, GridContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"{GetType().Name} does not support grouping.");

    /// <summary>
    /// The distinct values of one column for a filter's value list, sorted, without blanks (report those in
    /// <see cref="GridValuesResult.HasBlanks"/>), at most <see cref="GridValuesRequest.Limit"/> of them. Required
    /// when <see cref="Capabilities"/> includes value lists.
    /// </summary>
    protected virtual ValueTask<GridValuesResult> GetValuesAsync(GridValuesRequest request, GridContext context, CancellationToken cancellationToken) =>
        throw new NotSupportedException($"{GetType().Name} does not support value lists.");

    internal void Attach(GridColumnMap<T> columns, string gridId)
    {
        if (_columns is not null && !ReferenceEquals(_columns, columns))
            throw new InvalidOperationException($"Grid '{gridId}': this {GetType().Name} instance already serves another grid; create one per grid.");

        var capabilities = Capabilities;
        if (capabilities.Aggregation && !capabilities.Grouping)
            throw new InvalidOperationException($"Grid '{gridId}': {GetType().Name} declares aggregation without grouping (aggregates are shown on group rows).");
        if (capabilities.Grouping && !Overrides(nameof(GetGroupsAsync)))
            throw new InvalidOperationException($"Grid '{gridId}': {GetType().Name} declares grouping but does not override GetGroupsAsync.");
        if (capabilities.ValueLists && !Overrides(nameof(GetValuesAsync)))
            throw new InvalidOperationException($"Grid '{gridId}': {GetType().Name} declares value lists but does not override GetValuesAsync.");
        _columns = columns;
    }

    private bool Overrides(string method) =>
        GetType().GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Any(m => m.Name == method && m.GetBaseDefinition().DeclaringType == typeof(GridAdapter<T>) && m.DeclaringType != typeof(GridAdapter<T>));

    async ValueTask<GridRowsResult> IGridDataSource.GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await RowsAsync(query, context, cancellationToken);
        }
        catch (NotSupportedException ex)
        {
            throw new GridQueryException(ex.Message);
        }
    }

    async ValueTask<GridValuesResult> IGridDataSource.GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await GetValuesAsync(new GridValuesRequest(query.Column, query.EffectiveFilter(), query.QuickSearch, query.Search, query.Limit), context, cancellationToken);
        }
        catch (NotSupportedException ex)
        {
            throw new GridQueryException(ex.Message);
        }
    }

    private async ValueTask<GridRowsResult> RowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken)
    {
        var filter = query.EffectiveFilter();
        if (query.IsGroupLevel)
        {
            var groups = await GetGroupsAsync(new GridGroupsRequest(query.GroupColumn!, filter, query.QuickSearch, query.Aggregates), context, cancellationToken);
            return GridGrouping.Page(groups as List<GridGroupRow> ?? [.. groups], query);
        }

        var request = new GridRowsRequest(filter, query.QuickSearch, query.Sort, query.StartRow, query.Count, query.IncludeRowCount);
        var page = await GetRowsAsync(request, context, cancellationToken);
        var total = page.Total;
        if (total is null && query.IncludeRowCount)
            total = page.Rows.Count < request.Take ? request.Skip + page.Rows.Count : await CountAsync(request, context, cancellationToken);
        return GridRowsResult.FromRows(page.Rows as IReadOnlyList<object> ?? page.Rows.Cast<object>().ToList(), total);
    }
}

/// <summary>A request for leaf rows: the rows matching <see cref="Filter"/> and <see cref="QuickSearch"/>, sorted, from <see cref="Skip"/>.</summary>
/// <param name="Filter">The full row filter, including the group path when the rows are inside a group. Null for all rows.</param>
/// <param name="QuickSearch">The quick-search text, or null. Only set when the adapter declares quick search.</param>
/// <param name="Sort">The user's sort, possibly empty.</param>
/// <param name="Skip">Rows to skip.</param>
/// <param name="Take">Rows to return at most (<see cref="int.MaxValue"/> when a memory cache loads everything).</param>
/// <param name="IncludeRowCount">False when the caller does not need the total.</param>
public sealed record GridRowsRequest(GridFilter? Filter, string? QuickSearch, IReadOnlyList<GridSort> Sort, int Skip, int Take, bool IncludeRowCount = true);

/// <summary>A request for every group of <see cref="Column"/> among the rows matching <see cref="Filter"/> and <see cref="QuickSearch"/>.</summary>
public sealed record GridGroupsRequest(string Column, GridFilter? Filter, string? QuickSearch, IReadOnlyList<GridAggregate> Aggregates);

/// <summary>A request for the distinct values of <see cref="Column"/> among the rows matching <see cref="Filter"/> and <see cref="QuickSearch"/>.</summary>
/// <param name="Filter">The other columns' filters (the column's own filter is removed unless the client asked to keep it).</param>
/// <param name="Search">Text the values must contain (case-insensitive), or null.</param>
/// <param name="Limit">The most values to return; set <see cref="GridValuesResult.Truncated"/> when there are more.</param>
public sealed record GridValuesRequest(string Column, GridFilter? Filter, string? QuickSearch, string? Search, int Limit);

/// <summary>One block of rows, and the total number of matching rows when known.</summary>
public sealed record GridPage<T>(IReadOnlyList<T> Rows, long? Total = null);
