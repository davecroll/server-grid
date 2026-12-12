using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ServerGrid.Linq;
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
}
