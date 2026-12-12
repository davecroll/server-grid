using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.Linq;
using ServerGrid.Sql;
using ServerGridSample.Data;
using ServerGridSample.Grids;

namespace ServerGrid.Tests;

/// <summary>Builds sample-schema grids over generated trades with different sources, for comparing behaviour.</summary>
internal static class TestGrids
{
    public static readonly TradeDataset Data = TradeGenerator.Generate(5_000);
    public static readonly Trade[] Trades = Data.Trades.ToArray();

    /// <summary>
    /// The same trades as a database returns them without identity resolution: a new Trader, Counterparty and
    /// Instrument object, and new strings, on every row.
    /// </summary>
    public static readonly Trade[] Detached = Trades.Select(Detach).ToArray();

    public static readonly IServiceProvider Services = new ServiceCollection().BuildServiceProvider();

    public static GridDefinition InMemory() => Build("mem", g => g.FromItems(Trades));

    /// <summary>The IQueryable source over LINQ-to-Objects (same code path EF uses, minus SQL translation).</summary>
    public static GridDefinition Queryable() =>
        Build("q", g => g.FromQueryable(_ => Trades.AsQueryable(), o => o.StringMatcher = OrdinalIgnoreCaseMatcher.Instance));

    /// <summary>
    /// The queryable source over detached rows, registered with <c>WithMemoryCache</c>. <paramref name="onSourceRows"/>
    /// sees every rows query that reaches the source.
    /// </summary>
    public static GridDefinition Cached(Action<GridQuery>? onSourceRows = null) => Registered("cache", cached: true, g => g
        .FromQueryable(_ => Detached.AsQueryable(), o => o.StringMatcher = OrdinalIgnoreCaseMatcher.Instance)
        .Decorate((inner, _, _) => onSourceRows is null ? inner : new SpySource(inner, onSourceRows)));

    /// <summary>The sample's raw-SQL grid (same query and mapper) over SQLite, without the Postgres trigram search.</summary>
    public static GridDefinition Sql(Action<SqlGridOptions>? configure = null) =>
        Build("sql", g => g.FromSql(SqliteTrades.OpenAsync, TradesSqlGrid.Query, TradesSqlGrid.Read, configure));

    public static GridDefinition Build(string id, Func<GridBuilder<Trade>, GridBuilder<Trade>> source, IServiceProvider? services = null) =>
        source(new GridBuilder<Trade>(id).AddTradeColumns()).Build(services ?? Services);

    /// <summary>Registers a grid the way an app does (<c>AddGrid</c>, optionally <c>WithMemoryCache</c>) and resolves it.</summary>
    public static GridDefinition Registered(string id, bool cached, Func<GridBuilder<Trade>, GridBuilder<Trade>> source)
    {
        var services = new ServiceCollection();
        var registration = services.AddGrid(id, sp => Build(id, source, sp));
        if (cached) registration.WithMemoryCache();
        return services.BuildServiceProvider().GetRequiredService<IGridRegistry>().Find(id)!;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GridDefinition, IServiceProvider> GridServices = new();

    /// <summary>Makes <see cref="Context"/> (and so <see cref="Rows"/>) use <paramref name="services"/> for this grid.</summary>
    public static GridDefinition WithServices(this GridDefinition grid, IServiceProvider services)
    {
        GridServices.AddOrUpdate(grid, services);
        return grid;
    }

    public static GridContext Context(this GridDefinition grid, IServiceProvider? services = null) =>
        grid.CreateContext(services ?? (GridServices.TryGetValue(grid, out var own) ? own : Services), new ClaimsPrincipal(new ClaimsIdentity()));

    public static async Task<GridRowsResult> Rows(this GridDefinition grid, GridQuery query) =>
        await grid.GetRowsAsync(query, grid.Context());

    public static int[] Ids(this GridRowsResult result) => result.Rows!.Cast<Trade>().Select(t => t.Id).ToArray();

    private static Trade Detach(Trade t) => new()
    {
        Id = t.Id, TradeDate = t.TradeDate, BookedAt = t.BookedAt,
        TraderId = t.TraderId, Trader = new Trader { Id = t.Trader.Id, Name = Copy(t.Trader.Name) },
        Desk = Copy(t.Desk), Region = Copy(t.Region),
        CounterpartyId = t.CounterpartyId, Counterparty = new Counterparty { Id = t.Counterparty.Id, Name = Copy(t.Counterparty.Name) },
        InstrumentId = t.InstrumentId,
        Instrument = new Instrument { Id = t.Instrument.Id, Ticker = Copy(t.Instrument.Ticker), Name = Copy(t.Instrument.Name), Currency = Copy(t.Instrument.Currency) },
        Side = t.Side, Quantity = t.Quantity, Price = t.Price, Notional = t.Notional, Status = t.Status, IsSettled = t.IsSettled,
        Commission = t.Commission, Notes = t.Notes is null ? null : Copy(t.Notes),
    };

    private static string Copy(string s) => new(s.AsSpan());

    /// <summary>Records every rows query that reaches the wrapped source.</summary>
    public sealed class SpySource(IGridDataSource inner, Action<GridQuery> onRows) : IGridDataSource
    {
        public GridCapabilities Capabilities => inner.Capabilities;

        public ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken)
        {
            onRows(query);
            return inner.GetRowsAsync(query, context, cancellationToken);
        }

        public ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken) =>
            inner.GetValuesAsync(query, context, cancellationToken);
    }
}
