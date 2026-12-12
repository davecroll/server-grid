using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using ServerGrid.Linq;

namespace ServerGrid.Sql;

/// <summary>
/// Pushes filtering, sorting, paging, grouping, aggregation and value lists into SQL around a query you write, over
/// any ADO.NET provider. Rows are read by your mapper; nothing is materialised beyond the requested block (and the
/// group list at group levels). Semantics match the LINQ sources: blanks are null or empty text, text filters are
/// case-insensitive, set filters are exact.
/// </summary>
public sealed partial class SqlGridDataSource<T> : IGridDataSource, IGridCacheControl
{
    private readonly GridColumnMap<T> _columns;
    private readonly Func<GridContext, CancellationToken, ValueTask<DbConnection>> _openConnection;
    private readonly string _sql;
    private readonly Func<DbDataReader, T> _read;
    private readonly SqlGridOptions _options;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    public SqlGridDataSource(GridColumnMap<T> columns, Func<GridContext, CancellationToken, ValueTask<DbConnection>> openConnection,
        string sql, Func<DbDataReader, T> read, SqlGridOptions? options = null)
    {
        if (columns.Search is not null)
            throw new InvalidOperationException("GridBuilder.QuickSearch takes LINQ expressions, which a SQL grid cannot run. Use SqlGridOptions.QuickSearch(match, rank) with SQL instead.");
        _columns = columns;
        _openConnection = openConnection;
        _sql = sql;
        _read = read;
        _options = options ?? new SqlGridOptions();
        if (_options.Search is { } search)
            foreach (var text in new[] { search.Match, search.Rank }.OfType<string>())
                foreach (Match placeholder in Placeholder().Matches(text))
                    if (!columns.Contains(placeholder.Groups[1].Value))
                        throw new InvalidOperationException($"Quick search SQL uses '{placeholder.Value}', which is not a column.");
    }

    public GridCapabilities Capabilities => _options.Capabilities;

    public async ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken)
    {
        await using var connection = await _openConnection(context, cancellationToken);
        var sql = Writer(connection);
        var where = sql.Where(query.EffectiveFilter(), query.QuickSearch);

        if (query.IsGroupLevel)
        {
            var groups = await Cached($"g|{context.Partition}|{query.ViewKey()}|{query.AggregatesKey()}",
                () => GroupsAsync(connection, sql, where, query, cancellationToken));
            return GridGrouping.Page(groups, query);
        }

        long? count = query.IncludeRowCount
            ? await Cached($"c|{context.Partition}|{query.ViewKey()}", async () =>
                Convert.ToInt64(await ScalarAsync(connection, sql, $"SELECT COUNT(*) FROM ({_sql}) AS g{where}", cancellationToken), CultureInfo.InvariantCulture))
            : null;
        if (query.Count == 0) return GridRowsResult.FromRows([], count);

        var text = new StringBuilder($"SELECT g.* FROM ({_sql}) AS g{where}");
        sql.AppendOrderBy(text, query.Sort, query.QuickSearch);
        sql.AppendPaging(text, query.StartRow, query.Count);
        var rows = new List<object>(Math.Min(query.Count, 1000));
        await using var command = sql.Command(connection, text.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken)) rows.Add(_read(reader)!);
        return GridRowsResult.FromRows(rows, count);
    }

    public async ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken)
    {
        await using var connection = await _openConnection(context, cancellationToken);
        var sql = Writer(connection);
        var column = _columns[query.Column];
        var x = sql.Column(column.Key);
        var filter = sql.Where(query.EffectiveFilter(), query.QuickSearch);

        // Blanks: a separate query so NULL ordering cannot hide them behind the limit.
        var hasBlanks = false;
        if (column.IsNullable)
        {
            var exists = new StringBuilder($"SELECT 1 FROM ({_sql}) AS g{And(filter, sql.Blank(column, x))}");
            sql.AppendPaging(exists, 0, 1);
            hasBlanks = await ScalarAsync(connection, sql, exists.ToString(), cancellationToken) is not null;
        }

        var conditions = column.IsNullable ? And(filter, $"NOT {sql.Blank(column, x)}") : filter;
        var textSearch = query.Search is not null && column.IsText;
        if (textSearch) conditions = And(conditions, sql.Like(x, "%" + SqlWriter.EscapeLike(query.Search!) + "%"));

        var limit = query.Search is not null && !column.IsText ? _options.MaxValuesScan : query.Limit + 1;
        var text = new StringBuilder($"SELECT DISTINCT {x} FROM ({_sql}) AS g{conditions} ORDER BY {x}");
        sql.AppendPaging(text, 0, limit);
        var values = new List<object>();
        await using (var command = sql.Command(connection, text.ToString()))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            while (await reader.ReadAsync(cancellationToken))
                if (SqlWriter.FromDb(reader.GetValue(0), column.NonNullableType) is { } value) values.Add(value);

        if (query.Search is not null && !column.IsText)
        {
            // Search on the formatted value cannot run in SQL: filter the distinct values here.
            var matches = values.Where(v => GridFormatting.Format(v, column.Schema.Format).Contains(query.Search, StringComparison.OrdinalIgnoreCase)).ToList();
            return new GridValuesResult(matches.Take(query.Limit).ToList(), hasBlanks && "(Blanks)".Contains(query.Search, StringComparison.OrdinalIgnoreCase), matches.Count > query.Limit);
        }

        var truncated = values.Count > query.Limit;
        if (truncated) values.RemoveAt(values.Count - 1);
        return new GridValuesResult(values, hasBlanks && query.Search is null, truncated);
    }

    public void Invalidate(string? partition = null) => _cache.Clear();

    private async Task<List<GridGroupRow>> GroupsAsync(DbConnection connection, SqlWriter sql, string where, GridQuery query, CancellationToken cancellationToken)
    {
        var groupColumn = _columns[query.GroupColumn!];
        var aggregates = query.Aggregates.Select(a => (Column: _columns[a.Column], a.Func)).ToList();
        var key = sql.Column(groupColumn.Key);
        var select = new StringBuilder($"SELECT {key}, COUNT(*)");
        foreach (var (column, func) in aggregates)
        {
            var x = sql.Column(column.Key);
            select.Append(", ").Append(func switch
            {
                GridAggFunc.Count => "COUNT(*)",
                GridAggFunc.Sum => $"SUM({x})",
                GridAggFunc.Avg => $"AVG({x})",
                GridAggFunc.Min => $"MIN({x})",
                GridAggFunc.Max => $"MAX({x})",
                _ => throw new GridQueryException($"Unsupported aggregate {func}."),
            });
        }
        select.Append($" FROM ({_sql}) AS g{where} GROUP BY {key}");

        var rows = new List<object[]>();
        await using var command = sql.Command(connection, select.ToString());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new object[2 + aggregates.Count];
            row[0] = SqlWriter.FromDb(reader.GetValue(0), groupColumn.NonNullableType)!;
            row[1] = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
            for (var i = 0; i < aggregates.Count; i++)
                row[i + 2] = SqlWriter.FromDb(reader.GetValue(i + 2), AggregateType(aggregates[i].Column, aggregates[i].Func))!;
            rows.Add(row);
        }
        return GridGrouping.FromProjection(rows, groupColumn, aggregates);
    }

    /// <summary>The CLR type of an aggregate, matching the LINQ sources (integral sums are long, integral averages double).</summary>
    private static Type AggregateType(LinqGridColumn<T> column, GridAggFunc func)
    {
        var t = column.NonNullableType;
        var integral = t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte);
        return func switch
        {
            GridAggFunc.Count => typeof(long),
            GridAggFunc.Sum when integral => typeof(long),
            GridAggFunc.Avg when integral => typeof(double),
            GridAggFunc.Sum or GridAggFunc.Avg when t == typeof(float) => typeof(double),
            _ => t,
        };
    }

    private SqlWriter Writer(DbConnection connection)
    {
        var dialect = _options.Dialect ?? SqlDialect.For(connection)
            ?? throw new InvalidOperationException($"No SQL dialect for {connection.GetType().Name}; set SqlGridOptions.Dialect.");
        return new SqlWriter(dialect, _columns, _options);
    }

    private static string And(string where, string condition) => where.Length == 0 ? $" WHERE {condition}" : $"{where} AND {condition}";

    private static async Task<object?> ScalarAsync(DbConnection connection, SqlWriter sql, string text, CancellationToken cancellationToken)
    {
        await using var command = sql.Command(connection, text);
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is DBNull ? null : value;
    }

    private async Task<TValue> Cached<TValue>(string key, Func<Task<TValue>> factory)
    {
        if (_options.ResultCacheDuration <= TimeSpan.Zero) return await factory();
        if (_cache.TryGetValue(key, out TValue? hit)) return hit!;
        var value = await factory();
        _cache.Set(key, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.ResultCacheDuration, Size = 1 });
        return value;
    }

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_]*)\}")]
    internal static partial Regex Placeholder();

    /// <summary>Builds SQL fragments for one command, collecting its parameters.</summary>
    private sealed class SqlWriter(SqlDialect dialect, GridColumnMap<T> columns, SqlGridOptions options)
    {
        private readonly List<(string Name, object? Value)> _parameters = [];

        public string Column(string key) => "g." + dialect.QuoteIdentifier(key);

        public string Param(object? value)
        {
            var name = "@p" + _parameters.Count.ToString(CultureInfo.InvariantCulture);
            _parameters.Add((name, value));
            return name;
        }

        public DbCommand Command(DbConnection connection, string text)
        {
            var command = connection.CreateCommand();
            command.CommandText = text;
            // Only the parameters this command uses: a writer is shared by the queries of one call.
            foreach (var (name, value) in _parameters.Where(p => Regex.IsMatch(text, Regex.Escape(p.Name) + "(?![A-Za-z0-9_])")))
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = name;
                parameter.Value = value ?? DBNull.Value;
                command.Parameters.Add(parameter);
            }
            return command;
        }

        /// <summary><c> WHERE ...</c> for a filter plus quick search, or "" when nothing filters.</summary>
        public string Where(GridFilter? filter, string? quickSearch)
        {
            var parts = new List<string>();
            if (filter is not null) parts.Add(Predicate(filter));
            if (quickSearch is not null) parts.Add(QuickSearch(quickSearch));
            return parts.Count == 0 ? "" : " WHERE " + string.Join(" AND ", parts);
        }

        public void AppendOrderBy(StringBuilder sql, IReadOnlyList<GridSort> sorts, string? quickSearch)
        {
            var terms = new List<string>();
            if (sorts.Count == 0 && quickSearch is not null && options.Search?.Rank is { } rank)
                terms.Add($"({Expand(rank, quickSearch)}) DESC");
            terms.AddRange(sorts.Select(s => Column(s.Column) + (s.Descending ? " DESC" : " ASC")));
            if (columns.RowKey is { } key && sorts.All(s => s.Column != key.Key)) terms.Add(Column(key.Key) + " ASC");
            if (terms.Count > 0) sql.Append(" ORDER BY ").Append(string.Join(", ", terms));
        }

        public void AppendPaging(StringBuilder sql, int skip, int take) =>
            dialect.AppendPaging(sql, Param(take), skip > 0 ? Param(skip) : null);

        public string Like(string expression, string pattern) => dialect.Like(expression, Param(pattern));

        public string Blank(LinqGridColumn<T> column, string x) =>
            column.IsText ? $"({x} IS NULL OR {x} = '')" : column.IsNullable ? $"({x} IS NULL)" : "(1=0)";

        private string QuickSearch(string term)
        {
            var any = columns.QuickSearchColumns
                .Select(c => Column(c.Key))
                .Select(x => $"({x} IS NOT NULL AND {dialect.Like(x, "@searchPattern")})")
                .ToList();
            if (options.Search is { } search) any.Add($"({Expand(search.Match, term)})");
            if (any.Count == 0) return "(1=0)";
            AddSearchParameters(term);
            return "(" + string.Join(" OR ", any) + ")";
        }

        /// <summary>Replaces <c>{columnKey}</c> with column references; the search parameters are bound by name.</summary>
        private string Expand(string text, string term)
        {
            AddSearchParameters(term);
            return Placeholder().Replace(text, m => Column(m.Groups[1].Value));
        }

        private void AddSearchParameters(string term)
        {
            if (_parameters.Any(p => p.Name == "@search")) return;
            _parameters.Add(("@search", term));
            _parameters.Add(("@searchPattern", "%" + EscapeLike(term) + "%"));
        }

        private string Predicate(GridFilter filter) => filter switch
        {
            AndFilter and => "(" + string.Join(" AND ", and.Filters.Select(Predicate)) + ")",
            OrFilter or => "(" + string.Join(" OR ", or.Filters.Select(Predicate)) + ")",
            ConditionFilter c => Condition(columns[c.Column], c),
            SetFilter s => Set(columns[s.Column], s),
            _ => throw new NotSupportedException($"Unknown filter type {filter.GetType().Name}."),
        };

        private string Condition(LinqGridColumn<T> column, ConditionFilter filter)
        {
            var x = Column(column.Key);
            var op = filter.Operator;
            if (op is FilterOperator.IsEmpty) return Blank(column, x);
            if (op is FilterOperator.IsNotEmpty) return $"NOT {Blank(column, x)}";

            if (column.IsText)
            {
                var term = EscapeLike(Convert.ToString(filter.Value, CultureInfo.InvariantCulture) ?? "");
                var pattern = op switch
                {
                    FilterOperator.Contains or FilterOperator.NotContains => "%" + term + "%",
                    FilterOperator.StartsWith => term + "%",
                    FilterOperator.EndsWith => "%" + term,
                    FilterOperator.EqualTo or FilterOperator.NotEqualTo => term,
                    _ => throw new GridQueryException($"Operator {op} is not valid for text column '{column.Key}'."),
                };
                var positive = $"({x} IS NOT NULL AND {Like(x, pattern)})";
                return op is FilterOperator.NotContains or FilterOperator.NotEqualTo ? $"NOT {positive}" : positive;
            }

            // A date-only operand against a timestamp column means "that whole day".
            if ((filter.Value is DateOnly || filter.Value2 is DateOnly) &&
                (column.NonNullableType == typeof(DateTime) || column.NonNullableType == typeof(DateTimeOffset)))
                return DayRange(column, x, filter);

            if (filter.Value is null && op != FilterOperator.Between) return "(1=1)";
            string P(object? value) => Param(ToDb(column, value));
            return op switch
            {
                FilterOperator.EqualTo => $"{x} = {P(filter.Value)}",
                FilterOperator.NotEqualTo => column.IsNullable ? $"({x} <> {P(filter.Value)} OR {x} IS NULL)" : $"{x} <> {P(filter.Value)}",
                FilterOperator.GreaterThan => $"{x} > {P(filter.Value)}",
                FilterOperator.GreaterThanOrEqual => $"{x} >= {P(filter.Value)}",
                FilterOperator.LessThan => $"{x} < {P(filter.Value)}",
                FilterOperator.LessThanOrEqual => $"{x} <= {P(filter.Value)}",
                FilterOperator.Between => (filter.Value, filter.Value2) switch
                {
                    (null, null) => "(1=1)",
                    (null, var hi) => $"{x} <= {P(hi)}",
                    (var lo, null) => $"{x} >= {P(lo)}",
                    var (lo, hi) => $"({x} >= {P(lo)} AND {x} <= {P(hi)})",
                },
                _ => throw new GridQueryException($"Operator {op} is not valid for column '{column.Key}'."),
            };
        }

        private string DayRange(LinqGridColumn<T> column, string x, ConditionFilter filter)
        {
            string Start(object? v) => Boundary(v, 0);
            string Next(object? v) => Boundary(v, 1);
            string Boundary(object? v, int addDays)
            {
                var day = v switch
                {
                    DateOnly d => d,
                    DateTime dt => DateOnly.FromDateTime(dt),
                    _ => DateOnly.Parse(Convert.ToString(v, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
                };
                var start = day.AddDays(addDays).ToDateTime(TimeOnly.MinValue);
                return Param(column.NonNullableType == typeof(DateTimeOffset) ? (object)new DateTimeOffset(start, TimeSpan.Zero) : (object)start);
            }

            var v1 = filter.Value;
            var inDay = v1 is null ? "(1=1)" : $"({x} >= {Start(v1)} AND {x} < {Next(v1)})";
            return filter.Operator switch
            {
                FilterOperator.EqualTo => inDay,
                FilterOperator.NotEqualTo => $"NOT {inDay}",
                FilterOperator.GreaterThan => $"{x} >= {Next(v1)}",
                FilterOperator.GreaterThanOrEqual => $"{x} >= {Start(v1)}",
                FilterOperator.LessThan => $"{x} < {Start(v1)}",
                FilterOperator.LessThanOrEqual => $"{x} < {Next(v1)}",
                FilterOperator.Between => (filter.Value, filter.Value2) switch
                {
                    (null, null) => "(1=1)",
                    (null, var hi) => $"{x} < {Next(hi)}",
                    (var lo, null) => $"{x} >= {Start(lo)}",
                    var (lo, hi) => $"({x} >= {Start(lo)} AND {x} < {Next(hi)})",
                },
                _ => throw new GridQueryException($"Operator {filter.Operator} is not valid for column '{column.Key}'."),
            };
        }

        private string Set(LinqGridColumn<T> column, SetFilter filter)
        {
            var x = Column(column.Key);
            var includesBlank = filter.Values.Any(v => v is null or string { Length: 0 });
            var concrete = filter.Values.Where(v => v is not (null or string { Length: 0 })).Select(v => ToDb(column, v)).Distinct().ToList();

            string? test = null;
            if (concrete.Count > 0)
            {
                var list = $"{x} IN ({string.Join(", ", concrete.Select(Param))})";
                test = column.IsNullable ? $"({x} IS NOT NULL AND {list})" : list;
            }
            if (includesBlank && column.IsNullable)
            {
                var blank = Blank(column, x);
                test = test is null ? blank : $"({test} OR {blank})";
            }
            test ??= "(1=0)";
            return filter.Exclude ? $"NOT ({test})" : test;
        }

        /// <summary>A filter value as stored: the column's type, enums as numbers (or names).</summary>
        private object? ToDb(LinqGridColumn<T> column, object? value)
        {
            var converted = GridValueConverter.Convert(value, column.NonNullableType);
            if (converted is Enum e)
                return options.EnumsAsText ? e.ToString() : Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture);
            return converted;
        }

        /// <summary>A database value as the column's CLR type.</summary>
        public static object? FromDb(object? value, Type type) => value is null or DBNull ? null : GridValueConverter.Convert(value, type);

        public static string EscapeLike(string term) => term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
    }
}
