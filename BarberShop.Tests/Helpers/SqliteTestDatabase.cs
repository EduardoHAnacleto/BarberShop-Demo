using BarberShop.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BarberShop.Tests.Helpers;

/// <summary>
/// A real relational database, in memory (SQLite), for tests that depend on
/// what EF actually sends — which columns an UPDATE sets — rather than on
/// what a mock was told. The in-memory provider and the mocks cannot show
/// that a save from an old copy rewrote columns someone else had changed.
///
/// Every context from NewContext is a separate request's, over the same
/// database, which lives as long as this object. RunLockedAsync needs SQL
/// Server's sp_getapplock and cannot run here.
/// </summary>
public sealed class SqliteTestDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<AppDbContext> _options;

    public SqliteTestDatabase()
    {
        // A :memory: database lasts as long as its connection, so one stays
        // open for the whole test and every context shares it.
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(_connection)
            .Options;

        using var context = NewContext();
        context.Database.EnsureCreated();
    }

    public AppDbContext NewContext() => new(_options);

    public Infrastructure.UnitOfWork.UnitOfWork NewUnitOfWork() => new(NewContext());

    public void Dispose() => _connection.Dispose();
}
