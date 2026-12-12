using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.Linq;

namespace ServerGrid.EntityFrameworkCore;

public static class EfCoreGridBuilderExtensions
{
    /// <summary>
    /// Serves the grid from an EF Core query. Each call gets its own DbContext from <see cref="IDbContextFactory{TContext}"/>
    /// (register one with <c>AddDbContextFactory</c>/<c>AddPooledDbContextFactory</c>), disposed when the call ends —
    /// so concurrent requests from one Blazor circuit never share a context. Without a factory the request-scoped
    /// <typeparamref name="TDb"/> is used. Queries are no-tracking (with identity resolution, so rows that share a related entity share one object), async, and use LIKE for text matching.
    /// </summary>
    /// <param name="query">The base query, e.g. <c>db =&gt; db.Trades</c>.</param>
    public static GridBuilder<T> FromDbContext<T, TDb>(this GridBuilder<T> grid, Func<TDb, IQueryable<T>> query, Action<QueryableGridOptions<T>>? configure = null)
        where T : class where TDb : DbContext =>
        grid.FromDbContext<T, TDb>((db, _) => query(db), configure);

    /// <summary>
    /// As above, with access to the <see cref="GridContext"/>. A grid is a read projection shared by every caller:
    /// counts, group lists and memory caches are shared within a partition, so the query may depend on
    /// <see cref="GridContext.Partition"/> (e.g. the tenant, with <c>PartitionBy</c>) but must not filter rows per user.
    /// </summary>
    public static GridBuilder<T> FromDbContext<T, TDb>(this GridBuilder<T> grid, Func<TDb, GridContext, IQueryable<T>> query, Action<QueryableGridOptions<T>>? configure = null)
        where T : class where TDb : DbContext =>
        grid.FromQueryable(ctx =>
        {
            var factory = ctx.Services.GetService<IDbContextFactory<TDb>>();
            if (factory is null)
                return new QuerySource<T>(query(ctx.Services.GetRequiredService<TDb>(), ctx).AsNoTrackingWithIdentityResolution());
            var db = factory.CreateDbContext();
            return new QuerySource<T>(query(db, ctx).AsNoTrackingWithIdentityResolution(), db);
        }, options =>
        {
            options.UseEntityFrameworkCore();
            configure?.Invoke(options);
        });

    /// <summary>Async EF Core execution and LIKE-based case-insensitive matching for a queryable grid.</summary>
    public static QueryableGridOptions UseEntityFrameworkCore(this QueryableGridOptions options, LikeStringMatcher? matcher = null)
    {
        options.Executor = EfCoreQueryExecutor.Instance;
        options.StringMatcher = matcher ?? LikeStringMatcher.Default;
        return options;
    }
}
