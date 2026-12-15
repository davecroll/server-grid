using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.EntityFrameworkCore;

namespace ServerGrid.Tests;

/// <summary>
/// Owned and complex types come with their row, so columns reading through them need no projection, unlike
/// navigations: an entity EF builds through its constructor, with private setters, still makes a grid.
/// </summary>
public class OwnedAndComplexTypeTests : IAsyncLifetime
{
    public sealed class Customer(int id, string name)
    {
        public int Id { get; private set; } = id;
        public string Name { get; private set; } = name;
        public Address Address { get; private set; } = null!; // owned
        public Contact Contact { get; private set; } = null!; // complex
        public int RepId { get; private set; }
        public Rep Rep { get; private set; } = null!; // navigation

        public static Customer Create(int id, string name, string city, string email, int repId) =>
            new(id, name) { Address = new Address { City = city }, Contact = new Contact { Email = email }, RepId = repId };
    }

    public sealed class Supplier
    {
        public int Id { get; set; }
        public Address Address { get; set; } = null!; // owned
        public Contact Contact { get; set; } = null!; // complex
    }

    public sealed class Address { public string City { get; set; } = ""; }
    public sealed class Contact { public string Email { get; set; } = ""; }
    public sealed class Rep { public int Id { get; set; } public string Name { get; set; } = ""; }

    public sealed class CustomersDb(DbContextOptions<CustomersDb> options) : DbContext(options)
    {
        public DbSet<Customer> Customers => Set<Customer>();
        public DbSet<Rep> Reps => Set<Rep>();
        public DbSet<Supplier> Suppliers => Set<Supplier>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Customer>(c =>
            {
                c.OwnsOne(x => x.Address);
                c.ComplexProperty(x => x.Contact);
            });
            modelBuilder.Entity<Supplier>(c =>
            {
                c.OwnsOne(x => x.Address);
                c.ComplexProperty(x => x.Contact);
            });
        }
    }

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private ServiceProvider _services = null!;

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        _services = new ServiceCollection().AddDbContextFactory<CustomersDb>(o => o.UseSqlite(_connection)).BuildServiceProvider();
        await using var db = await _services.GetRequiredService<IDbContextFactory<CustomersDb>>().CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        db.Reps.Add(new Rep { Id = 1, Name = "Rep" });
        db.Customers.AddRange(Customer.Create(1, "Ada", "London", "ada@example.com", 1), Customer.Create(2, "Bob", "Paris", "bob@example.com", 1));
        db.Suppliers.Add(new Supplier { Id = 1, Address = new Address { City = "Oslo" }, Contact = new Contact { Email = "s@example.com" } });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task Columns_through_owned_and_complex_types_are_filled_without_a_projection()
    {
        var grid = new GridBuilder<Customer>("customers").RowKey(c => c.Id).Column(c => c.Id)
            .Column(c => c.Name)
            .Column("city", c => c.Address.City)
            .Column("email", c => c.Contact.Email)
            .FromDbContext<Customer, CustomersDb>(db => db.Customers)
            .Build(_services);

        var result = await grid.GetRowsAsync(new GridQuery
        {
            EndRow = 10,
            Filter = new ConditionFilter("city", FilterOperator.EqualTo, "Paris"),
        }, grid.Context(_services));

        var row = Assert.Single(result.Rows!);
        Assert.Equal("Paris", grid.RowAccessor.GetValue(row, "city"));
        Assert.Equal("bob@example.com", grid.RowAccessor.GetValue(row, "email"));
    }

    [Fact]
    public async Task Projected_rows_carry_their_owned_and_complex_values()
    {
        // Supplier can be projected (new Supplier { Id = x.Id, Address = x.Address, ... }), so it is.
        var grid = new GridBuilder<Supplier>("suppliers").RowKey(s => s.Id).Column(s => s.Id)
            .Column("city", s => s.Address.City)
            .Column("email", s => s.Contact.Email)
            .FromDbContext<Supplier, CustomersDb>(db => db.Suppliers)
            .Build(_services);

        var result = await grid.GetRowsAsync(new GridQuery { EndRow = 10, Select = ["city", "email"] }, grid.Context(_services));

        var row = Assert.Single(result.Rows!);
        Assert.Equal("Oslo", grid.RowAccessor.GetValue(row, "city"));
        Assert.Equal("s@example.com", grid.RowAccessor.GetValue(row, "email"));
    }

    [Fact]
    public void A_column_through_a_navigation_still_needs_a_projectable_row()
    {
        var builder = new GridBuilder<Customer>("customers").RowKey(c => c.Id).Column(c => c.Id)
            .Column("city", c => c.Address.City)
            .Column("rep", c => c.Rep.Name)
            .FromDbContext<Customer, CustomersDb>(db => db.Customers);

        var error = Assert.Throws<InvalidOperationException>(() => builder.Build(_services));
        Assert.Contains("column 'rep' reads a related object", error.Message);
    }
}
