using System.Text.Json.Serialization;

namespace ServerGrid;

/// <summary>Everything a front end needs to build its columns, sent as <c>GET {base}/{gridId}/schema</c>.</summary>
public sealed record GridSchema
{
    public required string Id { get; init; }
    public string? Title { get; init; }

    /// <summary>Key of the column holding the unique row id. Identifies rows and is the final sort key for stable paging.</summary>
    public required string RowKey { get; init; }

    public required IReadOnlyList<GridColumnSchema> Columns { get; init; }

    /// <summary>
    /// Values computed for each row after the source has read it (<c>Enrich</c>), e.g. the actions a workflow item
    /// allows. They travel in each row beside the columns, under these names, but are not columns: they are never
    /// sorted, filtered, grouped or searched, and group rows have none.
    /// </summary>
    public IReadOnlyList<string> Extras { get; init; } = [];

    /// <summary>
    /// What clients may ask for. Builders copy this from the data source when the grid is built, so it is the published,
    /// authoritative view: the normaliser rejects anything it does not allow before a source is called.
    /// </summary>
    public GridCapabilities Capabilities { get; init; } = GridCapabilities.All;

    /// <summary>
    /// The most a request may ask for. Published so front ends size their requests to fit (block size, value-list
    /// length); the normaliser enforces them before a source is called.
    /// </summary>
    public GridLimits Limits { get; init; } = GridLimits.Default;

    public GridColumnSchema? FindColumn(string key) => Columns.FirstOrDefault(c => c.Key == key);

    public GridColumnSchema GetColumn(string key) =>
        FindColumn(key) ?? throw new GridQueryException($"Unknown column '{key}'.");
}

/// <summary>Column metadata. The server is the source of truth for what a column is and what it supports.</summary>
public sealed record GridColumnSchema
{
    /// <summary>Stable identifier; also the property name of the value in row JSON.</summary>
    public required string Key { get; init; }
    public string? Header { get; init; }
    public GridDataType DataType { get; init; }

    /// <summary>CLR type of the value, when known. Used to coerce filter values. Not serialised.</summary>
    [JsonIgnore] public Type? ClrType { get; init; }

    public bool Nullable { get; init; }
    public bool Sortable { get; init; } = true;
    public bool Filterable { get; init; } = true;
    public bool Groupable { get; init; }

    /// <summary>Searched by the default quick search, a case-insensitive "contains" (text columns only).</summary>
    public bool Searchable { get; init; }

    public IReadOnlyList<GridAggFunc> AggFuncs { get; init; } = [];

    /// <summary>For <see cref="GridDataType.Enum"/>: the allowed values, in display order.</summary>
    public IReadOnlyList<string>? EnumValues { get; init; }

    /// <summary>
    /// Display format in .NET notation, understood by both front ends: <c>N0</c>/<c>N2</c> (grouped number),
    /// <c>F2</c> (fixed), <c>P1</c> (percent), <c>D</c> (plain integer), or a date pattern like <c>yyyy-MM-dd HH:mm</c>.
    /// </summary>
    public string? Format { get; init; }

    public int? Width { get; init; }
    public bool Hidden { get; init; }
    public GridPinned? Pinned { get; init; }

    /// <summary>
    /// Makes cells links. A URL template whose <c>{columnKey}</c> placeholders are replaced with that row's values,
    /// URL-encoded, e.g. <c>/traders/{traderId}</c>. Group rows are not linked.
    /// </summary>
    public string? Link { get; init; }

    /// <summary>
    /// A value carried in every row (e.g. the id behind a link) that is not shown as a column. Auxiliary columns are
    /// never sortable, filterable, groupable or searchable.
    /// </summary>
    public bool Auxiliary { get; init; }
}

/// <summary>What a data source can do. Front ends switch features off that the source does not support.</summary>
public sealed record GridCapabilities
{
    public static GridCapabilities All { get; } = new();

    /// <summary>Rows only: no grouping, aggregation, value lists or quick search. Enable what a source supports with <c>with { ... }</c>.</summary>
    public static GridCapabilities RowsOnly { get; } = new() { Grouping = false, Aggregation = false, ValueLists = false, QuickSearch = false };

    public bool Grouping { get; init; } = true;
    public bool Aggregation { get; init; } = true;
    public bool ValueLists { get; init; } = true;
    public bool QuickSearch { get; init; } = true;
}

/// <summary>
/// Request-size guardrails, enforced on every query before it reaches a data source. A block larger than
/// <see cref="MaxBlockSize"/> is rejected; a value list longer than <see cref="MaxValues"/> is cut short.
/// </summary>
public sealed record GridLimits
{
    public static GridLimits Default { get; } = new();

    public int MaxBlockSize { get; init; } = 1000;
    public int MaxValues { get; init; } = 5000;
    public int MaxGroupDepth { get; init; } = 6;
    public int MaxFilterNodes { get; init; } = 200;
    public int MaxSetValues { get; init; } = 10_000;
    public int MaxQuickSearchLength { get; init; } = 200;
}
