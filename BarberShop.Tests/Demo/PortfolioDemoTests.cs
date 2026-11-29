using BarberShop.API.Demo;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using BarberShop.Infrastructure.Data;
using BarberShop.Infrastructure.Data.InMemory;
using BarberShop.Infrastructure.UnitOfWork;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BarberShop.Tests.Demo;

// Portfolio (InMemory) demo: the relational rules emulated for the InMemory
// provider, the seeded dataset, and the guards on the shared demo accounts.
public class InMemoryIntegrityInterceptorTests
{
    private readonly string _database = Guid.NewGuid().ToString("N");

    private AppDbContext NewContext()
        => new(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(_database)
            .AddInterceptors(new InMemoryIntegrityInterceptor(DemoDatabase.DatabaseCascades))
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private async Task<(int WorkerId, int CustomerId, int ServiceId, int AppointmentId)> SeedBookingAsync()
    {
        await using var db = NewContext();
        var service = new Service { Name = "Cut", Duration = 30, Price = 10 };
        var worker = new Worker { Name = "W", Email = "w@x.com", ProvidedServices = [service] };
        var customer = new Customer { Name = "C", Email = "c@x.com" };
        var appointment = new Appointment
        {
            Worker = worker, Customer = customer, Service = service,
            ScheduledFor = new DateTime(2030, 1, 7, 9, 0, 0), Status = Status.Completed,
        };
        db.AddRange(service, worker, customer, appointment);
        await db.SaveChangesAsync();
        return (worker.Id, customer.Id, service.Id, appointment.Id);
    }

    [Fact]
    public async Task Deleting_a_worker_with_appointments_is_rejected_like_the_FK_in_schema_sql()
    {
        var ids = await SeedBookingAsync();

        await using var db = NewContext();
        db.Workers.Remove(await db.Workers.SingleAsync(w => w.Id == ids.WorkerId));

        var act = () => db.SaveChangesAsync();

        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Deleting_an_appointment_cascades_to_its_untracked_review()
    {
        var ids = await SeedBookingAsync();
        await using (var db = NewContext())
        {
            db.Reviews.Add(new Review
            {
                AppointmentId = ids.AppointmentId, CustomerId = ids.CustomerId,
                WorkerId = ids.WorkerId, Rating = 5,
            });
            await db.SaveChangesAsync();
        }

        await using (var db = NewContext())
        {
            db.Appointments.Remove(await db.Appointments.SingleAsync());
            await db.SaveChangesAsync();
        }

        await using var check = NewContext();
        (await check.Reviews.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Deleting_a_customer_cascades_their_waitlist_but_not_past_appointments()
    {
        var ids = await SeedBookingAsync();
        await using (var db = NewContext())
        {
            db.Waitlist.Add(new Waitlist
            {
                CustomerId = ids.CustomerId, WorkerId = ids.WorkerId,
                ServiceId = ids.ServiceId, PreferredDate = new DateTime(2030, 1, 8),
            });
            await db.SaveChangesAsync();
        }

        await using var context = NewContext();
        context.Customers.Remove(await context.Customers.SingleAsync());

        // The appointment (NO ACTION) still blocks the delete...
        await context.Invoking(c => c.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();

        // ...and with the appointment gone, the waitlist entry cascades.
        await using (var db = NewContext())
        {
            db.Appointments.Remove(await db.Appointments.SingleAsync());
            db.Customers.Remove(await db.Customers.SingleAsync());
            await db.SaveChangesAsync();
        }

        await using var check = NewContext();
        (await check.Waitlist.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Inserting_a_row_that_points_at_a_missing_principal_is_rejected()
    {
        var ids = await SeedBookingAsync();

        await using var db = NewContext();
        db.Appointments.Add(new Appointment
        {
            WorkerId = 999, CustomerId = ids.CustomerId, ServiceId = ids.ServiceId,
            ScheduledFor = new DateTime(2030, 1, 8, 9, 0, 0),
        });

        await db.Invoking(c => c.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task A_second_review_for_the_same_appointment_violates_the_unique_index()
    {
        var ids = await SeedBookingAsync();
        Review NewReview() => new()
        {
            AppointmentId = ids.AppointmentId, CustomerId = ids.CustomerId,
            WorkerId = ids.WorkerId, Rating = 4,
        };

        await using (var db = NewContext())
        {
            db.Reviews.Add(NewReview());
            await db.SaveChangesAsync();
        }

        await using var context = NewContext();
        context.Reviews.Add(NewReview());

        await context.Invoking(c => c.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Deleting_an_unreferenced_row_still_works()
    {
        await SeedBookingAsync();

        await using var db = NewContext();
        db.Services.Add(new Service { Name = "Unused", Duration = 15, Price = 5 });
        await db.SaveChangesAsync();

        db.Services.Remove(await db.Services.SingleAsync(s => s.Name == "Unused"));
        await db.SaveChangesAsync();

        (await db.Services.CountAsync()).Should().Be(1);
    }

    // UX_Appointments_Worker_ScheduledFor_Active holds one *live* booking per
    // worker and start time: its filter is [AppointmentStatus] IN (0, 1).
    private static readonly DateTime Slot = new(2030, 1, 8, 10, 0, 0);

    private async Task<int> BookAsync((int WorkerId, int CustomerId, int ServiceId, int AppointmentId) ids, Status status)
    {
        await using var db = NewContext();
        var appointment = NewBooking(ids, status);
        db.Appointments.Add(appointment);
        await db.SaveChangesAsync();
        return appointment.Id;
    }

    private static Appointment NewBooking((int WorkerId, int CustomerId, int ServiceId, int AppointmentId) ids, Status status)
        => new()
        {
            WorkerId = ids.WorkerId, CustomerId = ids.CustomerId, ServiceId = ids.ServiceId,
            ScheduledFor = Slot, Status = status, ServicePrice = 10,
        };

    [Fact]
    public async Task Two_live_bookings_for_one_worker_and_start_time_violate_the_booking_key()
    {
        var ids = await SeedBookingAsync();
        await BookAsync(ids, Status.Scheduled);

        var act = () => BookAsync(ids, Status.OnGoing);

        await act.Should().ThrowAsync<DbUpdateException>()
            .WithMessage("*UX_Appointments_Worker_ScheduledFor_Active*");
    }

    [Fact]
    public async Task A_cancelled_or_completed_booking_does_not_hold_its_slot()
    {
        var ids = await SeedBookingAsync();
        await BookAsync(ids, Status.Cancelled);
        await BookAsync(ids, Status.Completed);

        var act = () => BookAsync(ids, Status.Scheduled);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task Cancelling_a_booking_and_rebooking_its_slot_in_one_save_is_allowed()
    {
        var ids = await SeedBookingAsync();
        var first = await BookAsync(ids, Status.Scheduled);

        await using var db = NewContext();
        (await db.Appointments.SingleAsync(a => a.Id == first)).Status = Status.Cancelled;
        db.Appointments.Add(NewBooking(ids, Status.Scheduled));

        await db.Invoking(c => c.SaveChangesAsync()).Should().NotThrowAsync();
    }

    [Fact]
    public async Task Reactivating_a_cancelled_booking_over_a_live_one_is_rejected()
    {
        var ids = await SeedBookingAsync();
        var cancelled = await BookAsync(ids, Status.Cancelled);
        await BookAsync(ids, Status.Scheduled);

        await using var db = NewContext();
        (await db.Appointments.SingleAsync(a => a.Id == cancelled)).Status = Status.Scheduled;

        await db.Invoking(c => c.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
    }
}

// The in-process stand-in for sp_getapplock that Portfolio mode puts in front
// of UnitOfWork.RunLockedAsync (which takes no lock on the InMemory provider).
public class DemoCalendarLocksTests
{
    [Fact]
    public async Task A_second_holder_of_the_same_key_waits_for_the_first()
    {
        var locks = new DemoCalendarLocks();
        var first = await locks.AcquireAsync(["worker:1"], CancellationToken.None);

        var second = locks.AcquireAsync(["worker:1"], CancellationToken.None);
        await Task.Delay(100);
        second.IsCompleted.Should().BeFalse();

        await first.DisposeAsync();
        await (await second.WaitAsync(TimeSpan.FromSeconds(5))).DisposeAsync();
    }

    [Fact]
    public async Task Different_keys_do_not_wait_for_each_other()
    {
        var locks = new DemoCalendarLocks();
        await using var first = await locks.AcquireAsync(["worker:1"], CancellationToken.None);

        var second = locks.AcquireAsync(["worker:2"], CancellationToken.None);

        second.IsCompleted.Should().BeTrue();
        await (await second).DisposeAsync();
    }

    [Fact]
    public async Task Giving_up_on_a_lock_is_a_conflict_and_releases_the_keys_already_taken()
    {
        var locks = new DemoCalendarLocks(TimeSpan.FromMilliseconds(50));
        await using var held = await locks.AcquireAsync(["worker:2"], CancellationToken.None);

        // worker:1 is taken first (ordinal order), then worker:2 times out.
        var act = () => locks.AcquireAsync(["worker:2", "worker:1"], CancellationToken.None);

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeTrue();
        var again = locks.AcquireAsync(["worker:1"], CancellationToken.None);
        again.IsCompleted.Should().BeTrue("the failed attempt must release worker:1");
        await (await again).DisposeAsync();
    }

    [Fact]
    public async Task Operations_on_one_calendar_run_one_after_the_other_through_the_unit_of_work()
    {
        var locks = new DemoCalendarLocks();
        var database = Guid.NewGuid().ToString("N");
        var inside = 0;
        var overlapped = false;

        async Task<int> RunAsync()
        {
            await using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(database)
                .Options);
            using var unitOfWork = new DemoLockingUnitOfWork(new UnitOfWork(context), locks);
            return await unitOfWork.RunLockedAsync(["worker:1"], async () =>
            {
                if (Interlocked.Increment(ref inside) > 1)
                    overlapped = true;
                await Task.Delay(50);
                Interlocked.Decrement(ref inside);
                return 0;
            });
        }

        await Task.WhenAll(RunAsync(), RunAsync(), RunAsync());

        overlapped.Should().BeFalse();
    }
}

public class DemoDataSeederTests
{
    private static async Task<AppDbContext> SeededAsync(DateTime shopNow)
    {
        var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .AddInterceptors(new InMemoryIntegrityInterceptor(DemoDatabase.DatabaseCascades))
            .Options);
        await DemoDataSeeder.SeedAsync(db, shopNow);
        return db;
    }

    [Fact]
    public async Task Seeds_one_login_per_role_with_the_published_passwords()
    {
        await using var db = await SeededAsync(new DateTime(2026, 11, 25, 10, 0, 0));

        foreach (var account in DemoAccounts.All)
        {
            var user = await db.Users.SingleAsync(u => u.Email == account.Email);
            user.UserRole.Should().Be(account.Role);
            BCrypt.Net.BCrypt.Verify(account.Password, user.PasswordHash).Should().BeTrue();
        }

        (await db.Users.SingleAsync(u => u.UserRole == UserRoles.User)).WorkerId.Should().NotBeNull();
        (await db.Users.SingleAsync(u => u.UserRole == UserRoles.Client)).CustomerId.Should().NotBeNull();
    }

    [Fact]
    public async Task Demo_logins_get_the_same_id_and_stamp_on_every_seed_so_sessions_survive_resets()
    {
        await using var first = await SeededAsync(new DateTime(2026, 11, 25, 10, 0, 0));
        await using var second = await SeededAsync(new DateTime(2026, 12, 3, 15, 0, 0));

        var a = await first.Users.OrderBy(u => u.Id).Select(u => new { u.Id, u.Email, u.SecurityStamp }).ToListAsync();
        var b = await second.Users.OrderBy(u => u.Id).Select(u => new { u.Id, u.Email, u.SecurityStamp }).ToListAsync();

        b.Should().BeEquivalentTo(a, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task Bookings_respect_opening_hours_and_never_double_book_a_barber()
    {
        var now = new DateTime(2026, 11, 25, 10, 0, 0);
        await using var db = await SeededAsync(now);

        var appointments = await db.Appointments.Include(a => a.Service).ToListAsync();
        var hours = await db.BusinessSchedules.ToDictionaryAsync(b => b.DayOfWeek);

        appointments.Should().NotBeEmpty();
        foreach (var a in appointments)
        {
            var day = hours[a.ScheduledFor.DayOfWeek];
            day.IsOpen.Should().BeTrue();
            a.ScheduledFor.TimeOfDay.Should().BeGreaterThanOrEqualTo(day.OpenTime!.Value);
            a.ScheduledFor.TimeOfDay.Add(TimeSpan.FromMinutes(a.Service.Duration))
                .Should().BeLessThanOrEqualTo(day.CloseTime!.Value);

            if (a.Status == Status.Scheduled)
                a.ScheduledFor.Should().BeAfter(now);
            else
                a.ScheduledFor.Should().BeBefore(now);
        }

        appointments.GroupBy(a => (a.WorkerId, a.ScheduledFor))
            .Should().OnlyContain(g => g.Count() == 1);
        appointments.GroupBy(a => (a.CustomerId, a.ScheduledFor))
            .Should().OnlyContain(g => g.Count() == 1);
    }

    [Fact]
    public async Task The_demo_client_has_history_upcoming_visits_and_something_to_review()
    {
        await using var db = await SeededAsync(new DateTime(2026, 11, 25, 10, 0, 0));
        var jordan = await db.Users.Where(u => u.Email == DemoAccounts.Client.Email)
            .Select(u => u.CustomerId!.Value).SingleAsync();

        var mine = await db.Appointments.Where(a => a.CustomerId == jordan).ToListAsync();
        var reviewed = await db.Reviews.Where(r => r.CustomerId == jordan).Select(r => r.AppointmentId).ToListAsync();

        mine.Count(a => a.Status == Status.Completed).Should().Be(7);
        mine.Count(a => a.Status == Status.Scheduled).Should().Be(2);
        mine.Where(a => a.Status == Status.Completed).Select(a => a.Id)
            .Except(reviewed).Should().HaveCountGreaterThanOrEqualTo(2);
    }
}

public class DemoGuardsTests
{
    private static Mock<IUnitOfWork> UnitOfWorkWith(User user)
    {
        var users = new Mock<IUserRepository>();
        users.Setup(r => r.GetByIdAsync(user.Id, It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);
        users.Setup(r => r.GetByEmailAsync(user.Email)).ReturnsAsync(user);
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.Users).Returns(users.Object);
        return uow;
    }

    private static User DemoAdmin() => new() { Id = 1, Email = DemoAccounts.Admin.Email, PasswordHash = "x" };
    private static User Visitor() => new() { Id = 2, Email = "visitor@example.com", PasswordHash = "x" };

    [Fact]
    public async Task Demo_accounts_cannot_be_updated_or_deleted()
    {
        var inner = new Mock<IUsersService>(MockBehavior.Strict);
        var guard = new DemoUsersServiceGuard(inner.Object, UnitOfWorkWith(DemoAdmin()).Object);

        (await guard.Update(1, new UserRequestDTO { Email = "pwned@x.com" })).Success.Should().BeFalse();
        (await guard.Delete(1)).Success.Should().BeFalse();
    }

    [Fact]
    public async Task Other_accounts_go_through_to_the_real_service()
    {
        var inner = new Mock<IUsersService>();
        inner.Setup(s => s.Delete(2)).ReturnsAsync(Result<UserResponseDTO>.Ok(null!));
        var guard = new DemoUsersServiceGuard(inner.Object, UnitOfWorkWith(Visitor()).Object);

        (await guard.Delete(2)).Success.Should().BeTrue();
        inner.Verify(s => s.Delete(2), Times.Once);
    }

    [Fact]
    public async Task Demo_account_password_cannot_be_changed()
    {
        var inner = new Mock<IAuthService>(MockBehavior.Strict);
        var guard = new DemoAuthServiceGuard(
            inner.Object, UnitOfWorkWith(DemoAdmin()).Object, NullLogger<DemoAuthServiceGuard>.Instance);

        (await guard.ChangePasswordAsync(1, "Admin@123", "Something@123")).Success.Should().BeFalse();
    }

    [Fact]
    public async Task Failed_logins_never_accumulate_towards_a_lockout_on_demo_accounts()
    {
        var admin = DemoAdmin();
        admin.FailedLoginAttempts = 4;
        var uow = UnitOfWorkWith(admin);
        var inner = new Mock<IAuthService>();
        inner.Setup(s => s.LoginAsync(It.IsAny<LoginDTO>()))
            .ReturnsAsync(Result<AuthResponseDTO>.Fail("Invalid credentials"));
        var guard = new DemoAuthServiceGuard(inner.Object, uow.Object, NullLogger<DemoAuthServiceGuard>.Instance);

        await guard.LoginAsync(new LoginDTO { Email = admin.Email, Password = "wrong" });

        admin.FailedLoginAttempts.Should().Be(0);
        admin.LockoutEnd.Should().BeNull();
        uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task Logging_out_of_a_demo_account_does_not_revoke_other_visitors_sessions()
    {
        var inner = new Mock<IAuthService>(MockBehavior.Strict);
        var guard = new DemoAuthServiceGuard(
            inner.Object, UnitOfWorkWith(DemoAdmin()).Object, NullLogger<DemoAuthServiceGuard>.Instance);

        (await guard.LogoutAsync(1)).Success.Should().BeTrue();

        inner.Verify(s => s.LogoutAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Visitor_accounts_still_log_out_through_the_real_service()
    {
        var inner = new Mock<IAuthService>();
        inner.Setup(s => s.LogoutAsync(2)).ReturnsAsync(Result<bool>.Ok(true));
        var guard = new DemoAuthServiceGuard(
            inner.Object, UnitOfWorkWith(Visitor()).Object, NullLogger<DemoAuthServiceGuard>.Instance);

        await guard.LogoutAsync(2);

        inner.Verify(s => s.LogoutAsync(2), Times.Once);
    }

    [Fact]
    public async Task Forgot_password_issues_no_token_for_demo_accounts()
    {
        var inner = new Mock<IAuthService>(MockBehavior.Strict);
        var guard = new DemoAuthServiceGuard(
            inner.Object, UnitOfWorkWith(DemoAdmin()).Object, NullLogger<DemoAuthServiceGuard>.Instance);

        await guard.ForgotPasswordAsync(DemoAccounts.Admin.Email);

        inner.Verify(s => s.ForgotPasswordAsync(It.IsAny<string>()), Times.Never);
    }
}
