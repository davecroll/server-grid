namespace ServerGrid.Sql;

public sealed class SqlGridOptions
{
    /// <summary>The database's SQL flavour. Null picks one from the connection type (Npgsql, SQLite).</summary>
    public SqlDialect? Dialect { get; set; }

    /// <summary>Enum columns are stored as their names. By default they are stored as numbers.</summary>
    public bool EnumsAsText { get; set; }

    /// <summary>
    /// How long row counts and group lists are cached per (partition, filter), so scrolling one view skips the
    /// COUNT(*) / GROUP BY. Zero disables caching.
    /// </summary>
    public TimeSpan ResultCacheDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Distinct values scanned when a value-list search cannot run in SQL (non-text columns are searched as formatted).</summary>
    public int MaxValuesScan { get; set; } = 100_000;

    public GridCapabilities Capabilities { get; set; } = GridCapabilities.All;

    /// <summary>Extra quick-search SQL (see <see cref="QuickSearch"/>), or null.</summary>
    public SqlQuickSearch? Search { get; set; }

    /// <summary>
    /// Adds to quick search: rows matching <paramref name="match"/> are found as well as those where a
    /// quick-searchable column contains the term. With <paramref name="rank"/>, a search with no sort returns the
    /// highest-ranked rows first. In both, <c>{columnKey}</c> stands for a column of the grid's query, <c>@search</c>
    /// for the search term and <c>@searchPattern</c> for <c>%term%</c> (escaped for LIKE). For example, PostgreSQL
    /// trigram matching on trader names (index <c>traders.name</c> with <c>gin_trgm_ops</c>):
    /// <code>
    /// o.QuickSearch(
    ///     match: "{trader} % @search OR {trader} %&gt; @search",
    ///     rank: "GREATEST(similarity({trader}, @search), word_similarity(@search, {trader}))");
    /// </code>
    /// </summary>
    public SqlGridOptions QuickSearch(string match, string? rank = null)
    {
        Search = new SqlQuickSearch(match, rank);
        return this;
    }
}

/// <summary>SQL added to quick search: a predicate and an optional relevance score (higher is better).</summary>
public sealed record SqlQuickSearch(string Match, string? Rank);
