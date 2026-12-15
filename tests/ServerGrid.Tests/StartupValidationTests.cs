using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ServerGrid.EntityFrameworkCore;
using ServerGridSample.Data;

namespace ServerGrid.Tests;

public class StartupValidationTests
{
    private static Task StartAsync(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        register(services);
        var provider = services.BuildServiceProvider();
        return Task.WhenAll(provider.GetServices<IHostedService>().Select(s => s.StartAsync(CancellationToken.None)));
    }

    [Fact]
    public async Task Valid_grids_start()
    {
        await StartAsync(services =>
        {
            services.AddGrid("a", sp => TestGrids.Build("a", g => g.FromItems(TestGrids.Trades), sp));
            services.AddGrid("b", sp => TestGrids.Build("b", g => g.FromQueryable(_ => TestGrids.Trades.AsQueryable()), sp)).WithMemoryCache();
        });
    }

    [Fact]
    public async Task A_misconfigured_grid_stops_the_app_at_startup()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(services =>
        {
            services.AddGrid("ok", sp => TestGrids.Build("ok", g => g.FromItems(TestGrids.Trades), sp));
            services.AddGrid("cached", sp => TestGrids.Build("cached", g => g.FromItems(TestGrids.Trades), sp)).WithMemoryCache();
        }));
        Assert.Contains("'cached' cannot be cached", error.Message);

        var several = await Assert.ThrowsAsync<AggregateException>(() => StartAsync(services =>
        {
            services.AddGrid("x", _ => new GridBuilder<Trade>("x").Build(TestGrids.Services)); // no columns
            services.AddGrid("y", _ => new GridBuilder<Trade>("y").Column(t => t.Id).Build(TestGrids.Services)); // no source
        }));
        Assert.Contains("2 grids are misconfigured", several.Message);
    }

    private sealed class DeskGrid : GridConfiguration<Trade>
    {
        public override string Id => "desks";
        protected override void Configure(GridBuilder<Trade> grid) => grid.RowKey(t => t.Id).Column(t => t.Desk).FromItems(TestGrids.Trades);
    }

    [Fact]
    public async Task Startup_errors_name_the_grid_and_its_class()
    {
        // "Row key 'id' is not a column" comes from deep in the builder, which does not know the grid's id.
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(services => services.AddGrid<DeskGrid>()));
        Assert.Contains("Grid 'desks' (DeskGrid): Row key 'id' is not a column", error.Message);

        // Messages that already name the grid are left as they are.
        var cached = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(services =>
            services.AddGrid("cached", sp => TestGrids.Build("cached", g => g.FromItems(TestGrids.Trades), sp)).WithMemoryCache()));
        Assert.DoesNotContain("Grid 'cached': Grid 'cached'", cached.Message);
    }

    [Fact]
    public void Every_grid_needs_a_row_key()
    {
        // Without one, a query with no user sort has no ORDER BY, and blocks could repeat or skip rows.
        var builder = new GridBuilder<Trade>("keyless").Column(t => t.Id).Column(t => t.Desk).FromItems(TestGrids.Trades);
        var error = Assert.Throws<InvalidOperationException>(() => builder.Build(TestGrids.Services));
        Assert.Contains("has no RowKey", error.Message);

        var notAColumn = new GridBuilder<Trade>("k").RowKey(t => t.Id).Column(t => t.Desk).FromItems(TestGrids.Trades);
        Assert.Contains("'id' is not a column", Assert.Throws<InvalidOperationException>(() => notAColumn.Build(TestGrids.Services)).Message);
    }

    [Fact]
    public void An_ef_grid_needs_a_DbContext_factory()
    {
        // A grid runs blocks, counts and value lists at once; a single scoped DbContext would throw on the second.
        var services = new ServiceCollection().AddDbContext<TradesDb>().BuildServiceProvider();
        var builder = new GridBuilder<Trade>("ef").RowKey(t => t.Id).Column(t => t.Id).FromDbContext<Trade, TradesDb>(db => db.Trades);
        var error = Assert.Throws<InvalidOperationException>(() => builder.Build(services));
        Assert.Contains("AddDbContextFactory<TradesDb>", error.Message);
    }

    public sealed record TradeView(int Id, Trader Trader);

    [Fact]
    public void An_ef_grid_must_be_able_to_load_the_related_objects_its_columns_read()
    {
        // EF loads t.Trader only through a projection into a new row; a positional record can't be projected that
        // way, and the trader column would silently show blanks.
        var services = new ServiceCollection().AddDbContextFactory<TradesDb>(o => o.UseSqlite("Data Source=:memory:")).BuildServiceProvider();
        var builder = new GridBuilder<TradeView>("view").RowKey(t => t.Id).Column(t => t.Id).Column("trader", t => t.Trader.Name)
            .FromDbContext<TradeView, TradesDb>(db => db.Trades.Select(t => new TradeView(t.Id, t.Trader)));
        var error = Assert.Throws<InvalidOperationException>(() => builder.Build(services));
        Assert.Contains("column 'trader' reads a related object", error.Message);
        Assert.Contains("no parameterless constructor", error.Message);

        var direct = new GridBuilder<TradeView>("direct").RowKey(t => t.Id).Column(t => t.Id)
            .FromDbContext<TradeView, TradesDb>(db => db.Trades.Select(t => new TradeView(t.Id, t.Trader)));
        direct.Build(services); // no column reads through a navigation: fine
    }
}
