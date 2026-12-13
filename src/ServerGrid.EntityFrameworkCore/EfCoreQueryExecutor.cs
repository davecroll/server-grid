using Microsoft.EntityFrameworkCore;

namespace ServerGrid.EntityFrameworkCore;

/// <summary>Runs grid queries with EF Core's async APIs.</summary>
internal sealed class EfCoreQueryExecutor : IQueryExecutor
{
    public static EfCoreQueryExecutor Instance { get; } = new();

    public Task<List<TResult>> ToListAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken) =>
        query.ToListAsync(cancellationToken);

    public Task<long> LongCountAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken) =>
        query.LongCountAsync(cancellationToken);

    public Task<bool> AnyAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken) =>
        query.AnyAsync(cancellationToken);
}
