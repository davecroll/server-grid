using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ServerGrid.EntityFrameworkCore;

public static class EfCoreGridBuilderExtensions
{
    /// <summary>
    /// Serves the grid from an EF Core query. Each call gets its own DbContext from <see cref="IDbContextFactory{TContext}"/>,
    /// disposed when the call ends, because a grid runs several queries at once (blocks, counts, value lists) and one
    /// DbContext cannot. Register the factory with <c>AddDbContextFactory</c> or <c>AddPooledDbContextFactory</c>; the
    /// grid fails at startup without it. Queries are no-tracking (with identity resolution, so rows that share a
    /// related entity share one object), async, and use LIKE for text matching.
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
            var db = ctx.Services.GetRequiredService<IDbContextFactory<TDb>>().CreateDbContext();
            return new QuerySource<T>(query(db, ctx).AsNoTrackingWithIdentityResolution(), db);
        }, options =>
        {
            options.UseEntityFrameworkCore();
            configure?.Invoke(options);
        }, check: (columns, services) =>
        {
            if (services.GetService<IServiceProviderIsService>()?.IsService(typeof(IDbContextFactory<TDb>)) == false)
                throw new InvalidOperationException(
                    $"Grid '{grid.Id}' reads from {typeof(TDb).Name}, which has no IDbContextFactory<{typeof(TDb).Name}>. " +
                    $"Register one with services.AddDbContextFactory<{typeof(TDb).Name}>(...) or AddPooledDbContextFactory: " +
                    "a grid runs several queries at once, which one DbContext cannot.");
            if (QueryableGridDataSource<T>.WhyNotProjectable(columns, LoadedThroughNavigations<TDb>(services)) is { } reason)
                throw new InvalidOperationException($"Grid '{grid.Id}': {reason}. Otherwise EF would not load it and the column would show blanks.");
        });

    /// <summary>Async EF Core execution and LIKE-based case-insensitive matching for a queryable grid.</summary>
    public static QueryableGridOptions UseEntityFrameworkCore(this QueryableGridOptions options, LikeStringMatcher? matcher = null)
    {
        options.Executor = EfCoreQueryExecutor.Instance;
        options.StringMatcher = matcher ?? LikeStringMatcher.Default;
        return options;
    }

    /// <summary>
    /// Matches text with the provider's own case-insensitive LIKE instead of <c>lower(col) LIKE lower(pattern)</c>,
    /// e.g. on PostgreSQL (Npgsql): <c>options.UseLike((s, p, e) =&gt; EF.Functions.ILike(s, p, e))</c>.
    /// </summary>
    /// <param name="caseInsensitiveLike">Template taking (column, pattern, escape character).</param>
    public static TOptions UseLike<TOptions>(this TOptions options, Expression<Func<string, string, string, bool>> caseInsensitiveLike)
        where TOptions : QueryableGridOptions
    {
        options.StringMatcher = new LikeStringMatcher(caseInsensitiveLike);
        return options;
    }

    /// <summary>
    /// The types EF loads only when a query asks for them: entity types (and collections of them), but not owned or
    /// complex types, which come with their row. Without a factory to read the model from, any object counts.
    /// </summary>
    private static Func<Type, bool> LoadedThroughNavigations<TDb>(IServiceProvider services) where TDb : DbContext
    {
        if (services.GetService<IDbContextFactory<TDb>>() is not { } factory)
            return type => !type.IsValueType && type != typeof(string);
        using var db = factory.CreateDbContext();
        var entities = db.Model.GetEntityTypes().Where(e => !e.IsOwned()).Select(e => e.ClrType).ToHashSet();
        return type => entities.Contains(type) || ElementType(type) is { } element && entities.Contains(element);
    }

    private static Type? ElementType(Type type) =>
        type == typeof(string) ? null
        : type.IsArray ? type.GetElementType()
        : type.GetInterfaces().Append(type)
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
}
