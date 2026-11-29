using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BarberShop.Tests.Database;

/// <summary>
/// A writer that read a row, and saves after someone else has changed it,
/// must write only what it changed itself. GenericRepository.Update used to
/// mark every column modified, so the UPDATE rewrote the whole row from the
/// writer's old copy and put back what the other write had changed.
///
/// Against SQLite, because the question is which columns the UPDATE sets,
/// and only a relational provider generates one. Each unit of work here is
/// a separate request with its own context, over the same database.
/// </summary>
public sealed class StaleCopyWriteTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 7, 10, 12, 0, 0);

    private readonly SqliteTestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    // A booking for tomorrow, inside the 24-hour reminder window.
    private async Task<int> SeedBookingAsync()
    {
        using var context = _db.NewContext();
        var appointment = new Appointment
        {
            Customer = new Customer { Name = "Emily Johnson", Email = "emily@example.com" },
            Worker = new Worker { Name = "James Carter", Email = "james@example.com" },
            Service = new Service { Name = "Haircut", Duration = 30, Price = 35 },
            ScheduledFor = Now.AddHours(23).AddMinutes(30),
            Status = Status.Scheduled,
            ServicePrice = 35,
        };
        context.Appointments.Add(appointment);
        await context.SaveChangesAsync();
        return appointment.Id;
    }

    private async Task<Appointment> ReadBookingAsync(int id)
    {
        using var context = _db.NewContext();
        return await context.Appointments.AsNoTracking().SingleAsync(a => a.Id == id);
    }

    // Another request: staff push the booking back half an hour.
    private async Task DelayAsync(int id)
    {
        using var staff = _db.NewUnitOfWork();
        var booking = (await staff.Appointments.GetByIdAsync(id))!;
        booking.ScheduledFor = booking.ScheduledFor.AddMinutes(30);
        booking.LastUpdatedAt = DateTime.UtcNow;
        staff.Appointments.Update(booking);
        await staff.SaveAsync();
    }

    // Another request: the booking is cancelled.
    private async Task CancelAsync(int id)
    {
        using var staff = _db.NewUnitOfWork();
        var booking = (await staff.Appointments.GetByIdAsync(id))!;
        booking.Status = Status.Cancelled;
        booking.CompletedAt = DateTime.UtcNow;
        staff.Appointments.Update(booking);
        await staff.SaveAsync();
    }

    // =========================
    // REPOSITORY UPDATE
    // =========================
    [Fact]
    public async Task Update_SavedFromAStaleCopy_LeavesWhatAnotherWriteChanged()
    {
        var id = await SeedBookingAsync();
        var original = await ReadBookingAsync(id);

        using var slow = _db.NewUnitOfWork();
        var staleCopy = (await slow.Appointments.GetByIdAsync(id))!;

        await DelayAsync(id);

        staleCopy.Reminder24hSentAt = DateTime.UtcNow;
        slow.Appointments.Update(staleCopy);
        await slow.SaveAsync();

        var stored = await ReadBookingAsync(id);
        stored.ScheduledFor.Should().Be(original.ScheduledFor.AddMinutes(30), "the delay must survive");
        stored.Reminder24hSentAt.Should().NotBeNull("the stale writer's own change is still saved");
    }

    [Fact]
    public async Task Update_ForAFailedSignInSavedAfterAPasswordChange_KeepsTheNewPasswordAndStamp()
    {
        // The worst case of the old full-row write: the sign-in's copy was
        // read before the password change, and saving its attempt count put
        // the old hash and the old security stamp back — the old password
        // worked again, and the tokens the change revoked were valid again.
        int userId;
        using (var context = _db.NewContext())
        {
            var user = new User
            {
                Email = "emily@example.com",
                PasswordHash = "old-hash",
                SecurityStamp = "old-stamp",
                UserRole = UserRoles.Client,
            };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            userId = user.Id;
        }

        using var signIn = _db.NewUnitOfWork();
        var staleCopy = (await signIn.Users.GetByEmailAsync("emily@example.com"))!;

        using (var change = _db.NewUnitOfWork())
        {
            var user = (await change.Users.GetByIdAsync(userId))!;
            user.PasswordHash = "new-hash";
            user.SecurityStamp = "new-stamp";
            change.Users.Update(user);
            await change.SaveAsync();
        }

        staleCopy.FailedLoginAttempts++;
        signIn.Users.Update(staleCopy);
        await signIn.SaveAsync();

        using var check = _db.NewContext();
        var stored = await check.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        stored.PasswordHash.Should().Be("new-hash");
        stored.SecurityStamp.Should().Be("new-stamp");
        stored.FailedLoginAttempts.Should().Be(1);
    }

    [Fact]
    public async Task VirtualDelete_SavedFromAStaleCopy_KeepsAReschedule()
    {
        var id = await SeedBookingAsync();
        var original = await ReadBookingAsync(id);

        using var deleter = _db.NewUnitOfWork();
        var staleCopy = (await deleter.Appointments.GetByIdAsync(id))!;

        await DelayAsync(id);

        await deleter.Appointments.VirtualDelete(staleCopy);
        await deleter.SaveAsync();

        var stored = await ReadBookingAsync(id);
        stored.Status.Should().Be(Status.Deleted);
        stored.ScheduledFor.Should().Be(original.ScheduledFor.AddMinutes(30));
    }

    [Fact]
    public async Task Update_OfAnEntityTheContextIsNotTracking_IsRefused()
    {
        // With no loaded values to compare against, EF could only write every
        // column — the stale write again — so it is refused, not attached.
        var id = await SeedBookingAsync();
        var detached = await ReadBookingAsync(id);
        detached.ExtraDetails = "edited";

        using var uow = _db.NewUnitOfWork();
        var act = () => uow.Appointments.Update(detached);

        act.Should().Throw<InvalidOperationException>().WithMessage("*not tracking*");
        (await ReadBookingAsync(id)).ExtraDetails.Should().BeEmpty();
    }

    // =========================
    // REMINDER SWEEP
    // =========================
    // The sweep loads the Scheduled bookings, sends the emails, and saves its
    // "reminder sent" mark afterwards. These make the other write happen
    // while the email is going out, which is where it happens in production.
    private AppointmentReminderService ReminderSweep(IUnitOfWork uow, Func<Task> whileSending)
    {
        var email = new Mock<IEmailService>();
        email.Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns(whileSending);

        var clock = new Mock<IShopClock>();
        clock.Setup(c => c.Now).Returns(Now);

        return new AppointmentReminderService(
            uow, email.Object, clock.Object, NullLogger<AppointmentReminderService>.Instance);
    }

    [Fact]
    public async Task ReminderSweep_WhileTheBookingIsCancelled_LeavesItCancelled()
    {
        var id = await SeedBookingAsync();

        using var uow = _db.NewUnitOfWork();
        var sent = await ReminderSweep(uow, () => CancelAsync(id)).SendDueRemindersAsync();

        sent.Should().Be(1);
        var stored = await ReadBookingAsync(id);
        stored.Status.Should().Be(Status.Cancelled, "the sweep must not make it Scheduled again");
        stored.CompletedAt.Should().NotBeNull();
        stored.Reminder24hSentAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ReminderSweep_WhileTheBookingIsDelayed_KeepsTheNewTime()
    {
        var id = await SeedBookingAsync();
        var original = await ReadBookingAsync(id);

        using var uow = _db.NewUnitOfWork();
        await ReminderSweep(uow, () => DelayAsync(id)).SendDueRemindersAsync();

        var stored = await ReadBookingAsync(id);
        stored.ScheduledFor.Should().Be(original.ScheduledFor.AddMinutes(30), "the sweep must not move it back");
        stored.LastUpdatedAt.Should().NotBe(original.LastUpdatedAt);
        stored.Reminder24hSentAt.Should().NotBeNull();
    }
}
