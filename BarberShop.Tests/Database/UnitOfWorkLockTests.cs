using BarberShop.Application.Common;
using BarberShop.Domain.Models;
using BarberShop.Infrastructure.Data;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace BarberShop.Tests.Database;

/// <summary>
/// UnitOfWork.RunLockedAsync without a SQL Server. What can be pinned here is
/// what does not need one: that each attempt starts from an empty change
/// tracker, that the operation's changes are saved, and how sp_getapplock's
/// return code is read. Whether two requests really wait for each other is
/// covered by the end-to-end suite against a live database.
/// </summary>
public class UnitOfWorkLockTests
{
    private static AppDbContext NewContext(string name) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(name)
            .Options);

    private static Service MakeService(string name) =>
        new() { Name = name, Description = "", Duration = 30, Price = 10 };

    [Fact]
    public async Task RunLockedAsync_SavesWhatTheOperationStaged_AndReturnsItsResult()
    {
        var db = Guid.NewGuid().ToString();
        using (var uow = new Infrastructure.UnitOfWork.UnitOfWork(NewContext(db)))
        {
            var result = await uow.RunLockedAsync(["test:1"], async () =>
            {
                await uow.Services.AddAsync(MakeService("Haircut"));
                return 42;
            });

            result.Should().Be(42);
        }

        using var check = NewContext(db);
        (await check.Services.Select(s => s.Name).ToListAsync())
            .Should().Equal("Haircut");
    }

    [Fact]
    public async Task RunLockedAsync_DoesNotSaveWhatWasStagedBeforeIt()
    {
        // The execution strategy re-runs the operation after a transient
        // fault. If the tracker were not cleared at the start of an attempt,
        // the rows the failed attempt added would still be pending and the
        // retry would insert them a second time, next to its own.
        var db = Guid.NewGuid().ToString();
        using (var uow = new Infrastructure.UnitOfWork.UnitOfWork(NewContext(db)))
        {
            await uow.Services.AddAsync(MakeService("Left over from an earlier attempt"));

            await uow.RunLockedAsync(["test:1"], async () =>
            {
                await uow.Services.AddAsync(MakeService("Haircut"));
                return true;
            });
        }

        using var check = NewContext(db);
        (await check.Services.Select(s => s.Name).ToListAsync())
            .Should().Equal("Haircut");
    }

    [Fact]
    public async Task RunLockedAsync_RequiresALockKey()
    {
        using var uow = new Infrastructure.UnitOfWork.UnitOfWork(NewContext(Guid.NewGuid().ToString()));

        var act = () => uow.RunLockedAsync([" "], () => Task.FromResult(true));

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Theory]
    [InlineData(0)] // granted at once
    [InlineData(1)] // granted after waiting for another holder
    public void EnsureLockGranted_AcceptsAGrantedLock(int returnCode)
    {
        var act = () => Infrastructure.UnitOfWork.UnitOfWork.EnsureLockGranted(returnCode, "appointments:worker:1");

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData(-1)]   // timed out
    [InlineData(-2)]   // cancelled
    [InlineData(-3)]   // deadlock victim
    [InlineData(-999)] // bad call
    public void EnsureLockGranted_TurnsARefusedLockIntoAConflict(int returnCode)
    {
        // sp_getapplock does not raise an error when it gives up; it returns
        // a negative number. Treating that as granted would run the booking
        // unprotected. The conflict is marked LockNotAcquired so the booking
        // path does not mistake it for "that slot is taken".
        var act = () => Infrastructure.UnitOfWork.UnitOfWork.EnsureLockGranted(returnCode, "appointments:worker:1");

        act.Should().Throw<ConcurrencyConflictException>()
            .Where(e => e.LockNotAcquired && e.Message.Contains("appointments:worker:1"));
    }
}
