using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace ServerGridSample.Data;

public sealed class TradesDb(DbContextOptions<TradesDb> options) : DbContext(options)
{
    public DbSet<Trade> Trades => Set<Trade>();
    public DbSet<Trader> Traders => Set<Trader>();
    public DbSet<Counterparty> Counterparties => Set<Counterparty>();
    public DbSet<Instrument> Instruments => Set<Instrument>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // pg_trgm for the grids' fuzzy trader-name search. The GIN index serves searches on traders alone; the grids'
        // quick search ORs across joined columns, which no index can serve, so Postgres evaluates it per trade.
        modelBuilder.HasPostgresExtension("pg_trgm");
        modelBuilder.Entity<Trader>(e =>
        {
            e.ToTable("traders");
            e.Property(t => t.Id).ValueGeneratedNever();
            e.HasIndex(t => t.Name).HasDatabaseName(TradesDatabase.TraderNameTrigramIndex).HasMethod("gin").HasOperators("gin_trgm_ops");
        });
        modelBuilder.Entity<Counterparty>(e =>
        {
            e.ToTable("counterparties");
            e.Property(c => c.Id).ValueGeneratedNever();
        });
        modelBuilder.Entity<Instrument>(e =>
        {
            e.ToTable("instruments");
            e.Property(i => i.Id).ValueGeneratedNever();
        });

        var trade = modelBuilder.Entity<Trade>();
        trade.ToTable("trades");
        trade.HasKey(t => t.Id);
        trade.Property(t => t.Id).ValueGeneratedNever();
        trade.Property(t => t.BookedAt).HasColumnType("timestamp without time zone");
        trade.Property(t => t.Price).HasPrecision(18, 4);
        trade.Property(t => t.Notional).HasPrecision(20, 4);
        trade.Property(t => t.Commission).HasPrecision(18, 4);
        trade.HasOne(t => t.Trader).WithMany().HasForeignKey(t => t.TraderId);
        trade.HasOne(t => t.Counterparty).WithMany().HasForeignKey(t => t.CounterpartyId);
        trade.HasOne(t => t.Instrument).WithMany().HasForeignKey(t => t.InstrumentId);

        // Indexes on the columns people sort and filter by most (foreign keys get one each).
        trade.HasIndex(t => t.TradeDate);
        trade.HasIndex(t => t.Desk);
        trade.HasIndex(t => t.Notional);

        // snake_case column names everywhere.
        foreach (var entity in modelBuilder.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                property.SetColumnName(Regex.Replace(property.Name, "(?<=[a-z0-9])(?=[A-Z])", "_").ToLowerInvariant());
    }
}
