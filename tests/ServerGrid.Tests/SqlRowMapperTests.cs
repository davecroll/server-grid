using System.Data;
using System.Data.Common;
using ServerGrid.Sql;
using ServerGridSample.Data;

namespace ServerGrid.Tests;

/// <summary>FromSql without a read function: rows are filled from the columns' selectors.</summary>
public class SqlRowMapperTests
{
    [Fact]
    public async Task Every_column_matches_the_linq_source()
    {
        var sql = TestGrids.Sql();
        var linq = TestGrids.Queryable();
        var query = new GridQuery { Sort = [new GridSort("id")], EndRow = 300 };
        var sqlRows = (await sql.Rows(query)).Rows!;
        var linqRows = (await linq.Rows(query)).Rows!;

        Assert.Equal(linqRows.Count, sqlRows.Count);
        foreach (var (expected, actual) in linqRows.Zip(sqlRows))
            foreach (var column in sql.Schema.Columns)
                Assert.Equal(linq.RowAccessor.GetValue(expected, column.Key), sql.RowAccessor.GetValue(actual, column.Key));
    }

    public sealed record DeskTotal(string Desk, long Trades, decimal? Notional);

    [Fact]
    public async Task Positional_records_are_created_through_their_constructor()
    {
        var grid = new GridBuilder<DeskTotal>("desks")
            .RowKey(d => d.Desk)
            .Column(d => d.Desk)
            .Column(d => d.Trades)
            .Column(d => d.Notional)
            .FromSql(SqliteTrades.OpenAsync, "SELECT desk, count(*) AS trades, sum(notional) AS notional FROM trades GROUP BY desk")
            .Build(TestGrids.Services);

        var rows = (await grid.GetRowsAsync(new GridQuery { Sort = [new GridSort("desk")], EndRow = 100 }, grid.Context())).Rows!.Cast<DeskTotal>().ToList();
        var expected = TestGrids.Trades.GroupBy(t => t.Desk).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (g.Key, (long)g.Count())).ToList();
        Assert.Equal(expected, rows.Select(r => (r.Desk, r.Trades)));
        Assert.All(rows, r => Assert.NotNull(r.Notional));
    }

    public sealed class ReadOnlyName
    {
        public int Id { get; set; }
        public string Name => "fixed";
    }

    [Fact]
    public void Rows_it_cannot_fill_stop_the_grid_from_building()
    {
        var computed = Assert.Throws<InvalidOperationException>(() => new GridBuilder<Trade>("computed")
            .RowKey(t => t.Id)
            .Column(t => t.Id)
            .Column("gross", t => t.Price * t.Quantity)
            .FromSql(SqliteTrades.OpenAsync, "SELECT id, price * quantity AS gross FROM trades")
            .Build(TestGrids.Services));
        Assert.Contains("column 'gross' is computed", computed.Message);

        var readOnly = Assert.Throws<InvalidOperationException>(() => new GridBuilder<ReadOnlyName>("read-only")
            .RowKey(r => r.Id)
            .Column(r => r.Id)
            .Column(r => r.Name)
            .FromSql(SqliteTrades.OpenAsync, "SELECT id, name FROM traders")
            .Build(TestGrids.Services));
        Assert.Contains("ReadOnlyName.Name", readOnly.Message);

        // A read function takes over: nothing is checked.
        new GridBuilder<ReadOnlyName>("read-only")
            .RowKey(r => r.Id)
            .Column(r => r.Id)
            .Column(r => r.Name)
            .FromSql(SqliteTrades.OpenAsync, "SELECT id, name FROM traders", r => new ReadOnlyName { Id = r.GetInt32(0) })
            .Build(TestGrids.Services);
    }

    [Fact]
    public async Task A_query_without_a_column_says_which()
    {
        var grid = TestGrids.Build("narrow", g => g.FromSql(SqliteTrades.OpenAsync, "SELECT id, desk FROM trades"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => grid.Rows(new GridQuery { Sort = [new GridSort("id")], EndRow = 10 }));
        Assert.Contains("no column named 'tradeDate'", error.Message);
    }

    [Fact]
    public void An_unknown_database_needs_a_dialect_at_startup()
    {
        var error = Assert.Throws<InvalidOperationException>(() => TestGrids.Build("unknown", g => g.FromSql(new UnknownDataSource(), "SELECT 1")));
        Assert.Contains("no built-in dialect for UnknownConnection", error.Message);

        TestGrids.Build("unknown", g => g.FromSql(new UnknownDataSource(), "SELECT 1", o => o.Dialect = SqlDialect.PostgreSql));
    }

    private sealed class UnknownDataSource : DbDataSource
    {
        public override string ConnectionString => "";
        protected override DbConnection CreateDbConnection() => new UnknownConnection();
    }

    private sealed class UnknownConnection : DbConnection
    {
        [System.Diagnostics.CodeAnalysis.AllowNull] public override string ConnectionString { get; set; } = "";
        public override string Database => "";
        public override string DataSource => "";
        public override string ServerVersion => "";
        public override ConnectionState State => ConnectionState.Closed;
        public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();
        public override void Close() { }
        public override void Open() => throw new NotSupportedException();
        protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => throw new NotSupportedException();
        protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
    }
}
