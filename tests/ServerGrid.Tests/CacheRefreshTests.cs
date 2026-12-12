using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ServerGrid.Linq;
using ServerGridSample.Data;

namespace ServerGrid.Tests;

public class CacheRefreshTests
{
    [Fact]
    public async Task A_failed_refresh_is_logged_and_the_earlier_data_is_kept()
    {
        var logs = new ListLoggerProvider();
        var services = new ServiceCollection().AddLogging(b => b.AddProvider(logs)).BuildServiceProvider();
        var loads = 0;
        var grid = TestGrids.Build("refresh", g => g.FromLoader((_, _) =>
            Interlocked.Increment(ref loads) == 1
                ? Task.FromResult<IReadOnlyList<Trade>>(TestGrids.Trades.ToList())
                : throw new InvalidOperationException("database is down"),
            o => o.RefreshInterval = TimeSpan.FromMilliseconds(1)), services).WithServices(services);

        Assert.Equal(TestGrids.Trades.Count(), (await grid.Rows(new GridQuery { EndRow = 1 })).RowCount);
        await Task.Delay(5);
        Assert.Equal(TestGrids.Trades.Count(), (await grid.Rows(new GridQuery { EndRow = 1 })).RowCount); // stale, starts a refresh

        for (var i = 0; i < 200 && !logs.Entries.Any(e => e.Level == LogLevel.Error); i++) await Task.Delay(10);
        await Task.Delay(20);
        var error = Assert.Single(logs.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("'refresh' failed to refresh", error.Message);
        Assert.Contains("database is down", error.Exception!.Message);

        // The earlier data is still served, and the failed refresh is not retried on every request.
        Assert.Equal(TestGrids.Trades.Count(), (await grid.Rows(new GridQuery { EndRow = 1 })).RowCount);
        await Task.Delay(20);
        Assert.Equal(2, loads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_registry_invalidates_a_grid_by_id(bool decorated)
    {
        var loads = 0;
        var services = new ServiceCollection();
        services.AddGrid("live", sp => TestGrids.Build("live", g =>
        {
            g = g.FromLoader((_, _) =>
            {
                Interlocked.Increment(ref loads);
                return Task.FromResult<IReadOnlyList<Trade>>(TestGrids.Trades.ToList());
            });
            // A decorator hides the cache from a type check; invalidation must still reach it.
            return decorated ? g.Decorate((source, _, _) => new PassThrough(source)) : g;
        }, sp));
        var registry = services.BuildServiceProvider().GetRequiredService<IGridRegistry>();
        var grid = registry.Find("live")!;

        await grid.Rows(new GridQuery { EndRow = 1 });
        await grid.Rows(new GridQuery { EndRow = 1 });
        Assert.Equal(1, loads);

        registry.Invalidate("live");
        await grid.Rows(new GridQuery { EndRow = 1 });
        Assert.Equal(2, loads);

        Assert.Throws<ArgumentException>(() => registry.Invalidate("nope"));
    }

    private sealed class PassThrough(IGridDataSource inner) : IGridDataSource
    {
        public GridCapabilities Capabilities => inner.Capabilities;
        public ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken ct) => inner.GetRowsAsync(query, context, ct);
        public ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken ct) => inner.GetValuesAsync(query, context, ct);
    }

    private sealed class ListLoggerProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }

        private sealed class Logger(ListLoggerProvider owner) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (owner.Entries) owner.Entries.Add((logLevel, formatter(state, exception), exception));
            }
        }
    }
}
