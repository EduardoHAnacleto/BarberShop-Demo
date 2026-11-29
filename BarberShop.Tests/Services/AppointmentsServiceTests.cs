using AutoMapper;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Reflection;

namespace BarberShop.Tests.Services;

public class AppointmentsServiceTests
{
    // =========================
    // SETUP
    // =========================
    private readonly Mock<IUnitOfWork> _uow;
    private readonly Mock<IAppointmentRepository> _appointmentRepo;
    private readonly Mock<IServiceRepository> _serviceRepo;
    private readonly Mock<IWorkerRepository> _workerRepo;
    private readonly Mock<ICustomerRepository> _customerRepo;
    private readonly Mock<IRedisService> _redis;
    private readonly Mock<INotificationPublisher> _notifications;
    private readonly Mock<IWaitlistService> _waitlist;
    private readonly Mock<IShopClock> _clock;
    private DateTime _now;
    private readonly IMapper _mapper;
    private readonly AppointmentsService _sut;

    // RunLockedAsync, as far as these tests need it. Every lock key a call
    // asked for is recorded, _heldLocks is non-null only while an operation
    // is running inside one, and a test can make it fail the two ways the
    // real one does: before the operation (the lock was never granted) or
    // after it (the save at the commit was refused).
    private readonly List<string> _locksTaken = [];
    private IReadOnlyCollection<string>? _heldLocks;
    private Exception? _lockFailure;
    private Exception? _commitFailure;

    public AppointmentsServiceTests()
    {
        _appointmentRepo = new Mock<IAppointmentRepository>();

        // Conflict validation resolves the requested service's duration and
        // the worker's active appointments; default to a known 30-min service
        // and a free calendar so each test only overrides what it exercises.
        _serviceRepo = new Mock<IServiceRepository>();
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 1, Name = "Haircut", Duration = 30, Price = 35 });
        _appointmentRepo
            .Setup(r => r.GetByWorker(It.IsAny<int>()))
            .ReturnsAsync([]);

        // CreateRecurring resolves worker/customer once up front (for
        // validation and to attach to every occurrence it builds).
        _workerRepo = new Mock<IWorkerRepository>();
        _workerRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Worker, object>>[]>()))
            .ReturnsAsync(new Worker { Id = 1, Name = "John Barber" });

        _customerRepo = new Mock<ICustomerRepository>();
        _customerRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .ReturnsAsync(new Customer { Id = 1, Name = "Jane Doe" });

        _uow = new Mock<IUnitOfWork>();
        _uow.Setup(u => u.Appointments).Returns(_appointmentRepo.Object);
        _uow.Setup(u => u.Services).Returns(_serviceRepo.Object);
        _uow.Setup(u => u.Workers).Returns(_workerRepo.Object);
        _uow.Setup(u => u.Customers).Returns(_customerRepo.Object);
        _uow.Setup(u => u.SaveAsync()).ReturnsAsync(1);
        _uow.Setup(u => u.RunLockedAsync(
                It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<Func<Task<It.IsAnyType>>>(),
                It.IsAny<CancellationToken>()))
            .Returns(new InvocationFunc(invocation =>
                typeof(AppointmentsServiceTests)
                    .GetMethod(nameof(RunLockedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!
                    .MakeGenericMethod(invocation.Method.GetGenericArguments()[0])
                    .Invoke(this, [invocation.Arguments[0], invocation.Arguments[1]])!));

        _redis = new Mock<IRedisService>();
        _redis.Setup(r => r.GetAsync<List<AppointmentResponseDTO>>(It.IsAny<string>()))
            .ReturnsAsync((List<AppointmentResponseDTO>?)null);
        _redis.Setup(r => r.GetAsync<AppointmentResponseDTO>(It.IsAny<string>()))
            .ReturnsAsync((AppointmentResponseDTO?)null);
        _redis.Setup(r => r.SetAsync(It.IsAny<string>(), It.IsAny<List<AppointmentResponseDTO>>(), It.IsAny<TimeSpan?>()))
            .Returns(Task.CompletedTask);
        _redis.Setup(r => r.SetAsync(It.IsAny<string>(), It.IsAny<AppointmentResponseDTO>(), It.IsAny<TimeSpan?>()))
            .Returns(Task.CompletedTask);
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _notifications = new Mock<INotificationPublisher>();
        _notifications.Setup(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _waitlist = new Mock<IWaitlistService>();
        _waitlist.Setup(w => w.NotifyWaitlistForAsync(It.IsAny<int>(), It.IsAny<DateTime>()))
            .ReturnsAsync(0);

        // Create and reschedule now refuse a time that has already passed in
        // the shop's clock, so these tests need a clock they control.
        //
        // Pinned rather than tied to the wall clock: the conflict cases below
        // schedule against a hardcoded 2026-07-10, which was comfortably in
        // the future when they were written and is now in the past. They were
        // already time bombs; a fixed clock defuses them and makes the suite
        // give the same answer in any year. Tests that need "now" to move
        // assign _now themselves.
        _now = new DateTime(2026, 07, 01, 08, 00, 00);
        _clock = new Mock<IShopClock>();
        _clock.SetupGet(c => c.Now).Returns(() => _now);

        _mapper = new MapperConfiguration(cfg =>
        {
            cfg.AddProfile<MappingProfile>();
        }, NullLoggerFactory.Instance).CreateMapper();

        _sut = new AppointmentsService(
            _uow.Object, _mapper, _redis.Object, _notifications.Object,
            NullLogger<AppointmentsService>.Instance, _waitlist.Object, _clock.Object);
    }

    // =========================
    // HELPERS
    // =========================
    private async Task<T> RunLockedAsync<T>(IReadOnlyCollection<string> keys, Func<Task<T>> operation)
    {
        if (_lockFailure is not null)
            throw _lockFailure;

        // The same key twice is one lock, as in UnitOfWork.
        var distinct = keys.Distinct().ToList();
        _locksTaken.AddRange(distinct);
        _heldLocks = distinct;
        try
        {
            var result = await operation();
            if (_commitFailure is not null)
                throw _commitFailure;
            return result;
        }
        finally
        {
            _heldLocks = null;
        }
    }

    // The booking path stages its write inside RunLockedAsync, which saves
    // it. It must not call SaveAsync itself: a retried attempt would then
    // save outside the commit that releases the lock.
    private void ShouldHaveBeenWrittenUnderLock(params string[] keys)
    {
        _locksTaken.Should().BeEquivalentTo(keys);
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // RunLockedAsync saves whatever its operation staged, so a refusal has to
    // return before anything is added or updated.
    private void ShouldHaveStagedNothing()
    {
        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Never);
        _appointmentRepo.Verify(r =>
            r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Never);
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    private static Appointment MakeAppointment(
        int id = 1,
        Status status = Status.Scheduled,
        DateTime? scheduledFor = null) => new()
        {
            Id = id,
            WorkerId = 1,
            CustomerId = 1,
            ServiceId = 1,
            Status = status,
            ScheduledFor = scheduledFor ?? DateTime.UtcNow.AddDays(1),
            Worker = new Worker { Id = 1, Name = "John Barber" },
            Customer = new Customer { Id = 1, Name = "Jane Doe" },
            Service = new Service { Id = 1, Name = "Haircut" }
        };

    private static AppointmentRequestDTO MakeRequestDTO(
        Status status = Status.Scheduled,
        DateTime? scheduledFor = null) => new()
        {
            WorkerId = 1,
            CustomerId = 1,
            ServiceId = 1,
            Status = status,
            ScheduledFor = scheduledFor ?? DateTime.UtcNow.AddDays(1)
        };

    private static RecurringAppointmentRequestDTO MakeRecurringRequestDTO(
        DateTime? scheduledFor = null, int repeatWeeks = 3) => new()
        {
            WorkerId = 1,
            CustomerId = 1,
            ServiceId = 1,
            ScheduledFor = scheduledFor ?? DateTime.Parse("2026-07-10T14:00:00"),
            RepeatWeeks = repeatWeeks,
        };

    // A 30-minute booking on 2026-07-10 at time ("14:00") with workerId.
    private static Appointment Booking(
        int id, string time, int workerId = 1, Status status = Status.Scheduled)
    {
        var booking = MakeAppointment(id, status, At(time));
        booking.WorkerId = workerId;
        booking.Worker = new Worker { Id = workerId, Name = $"Barber {workerId}" };
        booking.Service = new Service { Id = 1, Name = "Haircut", Duration = 30, Price = 35 };
        return booking;
    }

    private static DateTime At(string time) => DateTime.Parse($"2026-07-10T{time}:00");

    // Where GetByIdAsync finds each of these, by its id.
    private void SetupAppointments(params Appointment[] appointments)
    {
        foreach (var appointment in appointments)
            _appointmentRepo
                .Setup(r => r.GetByIdAsync(
                    appointment.Id,
                    It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
                .ReturnsAsync(appointment);
    }

    // What GetByWorker reads for workerId: the worker's whole calendar, any
    // booking being changed included, as the repository returns it.
    private void SetupCalendar(int workerId, params Appointment[] bookings) =>
        _appointmentRepo
            .Setup(r => r.GetByWorker(workerId))
            .ReturnsAsync(bookings.ToList());

    // =========================
    // GET ALL
    // =========================

    [Fact]
    public async Task GetAllAsync_WhenAppointmentsExist_ReturnsMappedDtoList()
    {
        // Arrange
        var appointments = new List<Appointment>
        {
            MakeAppointment(1),
            MakeAppointment(2)
        };

        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(appointments);

        // Act
        var result = await _sut.GetAllAsync();

        // Assert
        result.Should().HaveCount(2);
        result[0].WorkerName.Should().Be("John Barber");
        result[0].CustomerName.Should().Be("Jane Doe");
        result[0].ServiceName.Should().Be("Haircut");
    }

    [Fact]
    public async Task GetAllAsync_WhenNoAppointmentsExist_ReturnsEmptyList()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync([]);

        // Act
        var result = await _sut.GetAllAsync();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    // =========================
    // GET BY ID
    // =========================

    [Fact]
    public async Task GetByIdAsync_WhenAppointmentExists_ReturnsMappedDto()
    {
        // Arrange
        var appointment = MakeAppointment(1);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(appointment);

        // Act
        var result = await _sut.GetByIdAsync(1);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(1);
        result.WorkerName.Should().Be("John Barber");
        result.CustomerName.Should().Be("Jane Doe");
        result.ServiceName.Should().Be("Haircut");
        result.Status.Should().Be(Status.Scheduled);
    }

    [Fact]
    public async Task GetByIdAsync_WhenAppointmentNotFound_ReturnsNull()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        // Act
        var result = await _sut.GetByIdAsync(99);

        // Assert
        result.Should().BeNull();
    }

    // =========================
    // CREATE
    // =========================

    [Fact]
    public async Task Create_WithValidDto_ReturnsSuccessWithMappedDto()
    {
        // Arrange
        var dto = MakeRequestDTO();

        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        // Act
        var result = await _sut.Create(dto);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.WorkerId.Should().Be(1);
        result.Data.CustomerId.Should().Be(1);
        result.Data.ServiceId.Should().Be(1);
        result.Data.Status.Should().Be(Status.Scheduled);

        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.Is<Appointment>(a => a.WorkerId == 1 && a.CustomerId == 1),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);

        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Create_IgnoresTheStatusInTheBody_AndStoresScheduled()
    {
        // POST /api/appointments is anonymous. The status used to be mapped
        // from the body, so a caller could book an appointment that was
        // already Completed — revenue, a loyalty visit and a review, for
        // something that never happened.
        var dto = MakeRequestDTO(Status.Completed);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        var result = await _sut.Create(dto);

        result.Success.Should().BeTrue();
        result.Data!.Status.Should().Be(Status.Scheduled);
        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.Is<Appointment>(a => a.Status == Status.Scheduled && a.CompletedAt == null),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);
    }

    [Fact]
    public async Task Create_StoresTheServicesCurrentPriceOnTheBooking()
    {
        // Revenue is summed from the booking's own price, so it must be
        // copied at booking time; reading Service.Price later would rewrite
        // history whenever the price list changes.
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        var result = await _sut.Create(MakeRequestDTO());

        result.Success.Should().BeTrue();
        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.Is<Appointment>(a => a.ServicePrice == 35m),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);
    }

    [Fact]
    public async Task Create_WhenTheInsertLosesARace_ReturnsSlotNoLongerAvailable()
    {
        // The slot was free when read, but another request inserted the same
        // worker and start time first and the unique key refused this one.
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);
        _commitFailure = new ConcurrencyConflictException("duplicate key", new Exception("2601"));

        var result = await _sut.Create(MakeRequestDTO());

        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // =========================
    // CREATE — THE WORKER'S LOCK
    // =========================

    // Records which locks were held each time the worker's calendar was read
    // for overlaps and each time a booking was staged.
    private (List<string?> CalendarReads, List<string?> Inserts) RecordWhatIsHeld()
    {
        var calendarReads = new List<string?>();
        var inserts = new List<string?>();
        string? Held() => _heldLocks is null ? null : string.Join(",", _heldLocks.Order());

        _appointmentRepo
            .Setup(r => r.GetByWorker(It.IsAny<int>()))
            .Callback(() => calendarReads.Add(Held()))
            .ReturnsAsync([]);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .Callback(() => inserts.Add(Held()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);
        _appointmentRepo
            .Setup(r => r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .Callback(() => inserts.Add(Held()));

        return (calendarReads, inserts);
    }

    [Fact]
    public async Task Create_ReadsTheCalendarAndInsertsWhileHoldingTheWorkersLock()
    {
        // The overlap read and the insert used to run back to back with
        // nothing held, so a 60-minute booking at 10:00 and a 30-minute one
        // at 10:30, sent together, both read "free" and both landed — the
        // unique key only catches two bookings at the same start time. Both
        // must now happen inside one hold of the worker's lock.
        var (calendarReads, inserts) = RecordWhatIsHeld();

        var result = await _sut.Create(MakeRequestDTO());

        result.Success.Should().BeTrue();
        calendarReads.Should().NotBeEmpty().And.OnlyContain(held => held == "appointments:worker:1");
        inserts.Should().Equal("appointments:worker:1");
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Create_WhenTheWorkersLockCannotBeTaken_LetsTheConflictThroughAs409()
    {
        // A lock that never came says nothing about the slot, so it must not
        // be answered "This time slot is no longer available" like a refused
        // insert. It reaches the global handler, which answers 409 "try
        // again" (see GlobalExceptionHandlerTests).
        _lockFailure = new ConcurrencyConflictException("lock timed out") { LockNotAcquired = true };

        var act = () => _sut.Create(MakeRequestDTO());

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeTrue();
        ShouldHaveStagedNothing();
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task Create_ReturnsTheIdTheCommitAssigned()
    {
        // The id is generated by the database when the lock's transaction
        // commits, after the operation returns, so the response must be
        // mapped from the entity afterwards rather than inside the lock.
        Appointment? staged = null;
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .Callback((Appointment a, System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => staged = a)
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);
        _uow.Setup(u => u.RunLockedAsync(
                It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<Func<Task<Result<Appointment>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (IReadOnlyCollection<string> _, Func<Task<Result<Appointment>>> op, CancellationToken _) =>
            {
                var outcome = await op();
                staged!.Id = 501; // what SaveChanges does at the commit
                return outcome;
            });

        var result = await _sut.Create(MakeRequestDTO());

        result.Data!.Id.Should().Be(501);
    }

    // =========================
    // CREATE — CONFLICT VALIDATION
    // =========================

    // Existing active appointment for the same worker occupying [14:00, 14:30).
    private void SetupExistingAppointment(
        string time = "14:00", int durationMinutes = 30, Status status = Status.Scheduled)
    {
        var existing = MakeAppointment(99, status, DateTime.Parse($"2026-07-10T{time}:00"));
        existing.Service = new Service { Id = 9, Name = "Any", Duration = durationMinutes, Price = 10 };
        _appointmentRepo
            .Setup(r => r.GetByWorker(1))
            .ReturnsAsync([existing]);
    }

    [Fact]
    public async Task Create_WhenSlotOverlapsExistingAppointment_Fails()
    {
        // Arrange — request 30-min service at 14:00, worker already booked 14:00.
        SetupExistingAppointment("14:00", 30);
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T14:00:00"));

        // Act
        var result = await _sut.Create(dto);

        // Assert — the overlapping booking is rejected, nothing persisted.
        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Create_WhenRequestedDurationRunsIntoExistingAppointment_Fails()
    {
        // Arrange — 50-min service at 13:30 would run to 14:20, overlapping 14:00.
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 1, Name = "Combo", Duration = 50, Price = 55 });
        SetupExistingAppointment("14:00", 30);
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T13:30:00"));

        // Act
        var result = await _sut.Create(dto);

        // Assert
        result.Success.Should().BeFalse();
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Create_WhenAdjacentToExistingAppointment_Succeeds()
    {
        // Arrange — existing [14:00, 14:30); new 30-min booking at 14:30 is fine.
        SetupExistingAppointment("14:00", 30);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T14:30:00"));

        // Act
        var result = await _sut.Create(dto);

        // Assert — touching boundaries do not overlap.
        result.Success.Should().BeTrue();
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Create_WhenCancelledAppointmentOccupiesSlot_Succeeds()
    {
        // Arrange — a cancelled booking must not block the slot.
        SetupExistingAppointment("14:00", 30, Status.Cancelled);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T14:00:00"));

        // Act
        var result = await _sut.Create(dto);

        // Assert
        result.Success.Should().BeTrue();
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    // =========================
    // CREATE RECURRING
    // =========================

    [Fact]
    public async Task CreateRecurring_WithValidDto_CreatesAllOccurrencesWithSharedRecurrenceId()
    {
        // Arrange
        var dto = MakeRecurringRequestDTO(repeatWeeks: 3);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        // Act
        var result = await _sut.CreateRecurring(dto);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.Created.Should().HaveCount(3);
        result.Data.SkippedDates.Should().BeEmpty();
        result.Data.RecurrenceId.Should().NotBe(Guid.Empty);

        var expectedDates = new[] { 0, 7, 14 }.Select(d => dto.ScheduledFor.AddDays(d));
        result.Data.Created.Select(a => a.ScheduledFor).Should().BeEquivalentTo(expectedDates);

        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.Is<Appointment>(a => a.RecurrenceId == result.Data.RecurrenceId),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Exactly(3));
        // One lock for the whole series, not one per week.
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task CreateRecurring_PricesEveryOccurrenceAtTodaysPrice()
    {
        var dto = MakeRecurringRequestDTO(repeatWeeks: 3);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeTrue();
        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.Is<Appointment>(a => a.ServicePrice == 35m && a.Status == Status.Scheduled),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Exactly(3));
    }

    [Fact]
    public async Task CreateRecurring_SkipsOccurrencesThatConflict()
    {
        // Arrange — an existing appointment occupies the 2nd occurrence (week +7).
        var dto = MakeRecurringRequestDTO(repeatWeeks: 3);
        var conflictingDate = dto.ScheduledFor.AddDays(7);
        var existing = MakeAppointment(99, Status.Scheduled, conflictingDate);
        existing.Service = new Service { Id = 9, Name = "Any", Duration = 30, Price = 10 };
        _appointmentRepo.Setup(r => r.GetByWorker(1)).ReturnsAsync([existing]);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        // Act
        var result = await _sut.CreateRecurring(dto);

        // Assert
        result.Success.Should().BeTrue();
        result.Data!.Created.Should().HaveCount(2);
        result.Data.SkippedDates.Should().ContainSingle().Which.Should().Be(conflictingDate);
    }

    [Fact]
    public async Task CreateRecurring_WhenAllOccurrencesConflict_ReturnsFail()
    {
        // Arrange — a weekly recurring conflict (e.g. another standing booking)
        // blocks every single occurrence. Duration must be explicit — the
        // MakeAppointment default Service has Duration 0 (zero-width, never
        // overlaps), same caveat as SetupExistingAppointment above.
        var dto = MakeRecurringRequestDTO(repeatWeeks: 2);
        var blocker1 = MakeAppointment(97, Status.Scheduled, dto.ScheduledFor);
        blocker1.Service = new Service { Id = 9, Name = "Any", Duration = 30, Price = 10 };
        var blocker2 = MakeAppointment(98, Status.Scheduled, dto.ScheduledFor.AddDays(7));
        blocker2.Service = new Service { Id = 9, Name = "Any", Duration = 30, Price = 10 };
        _appointmentRepo.Setup(r => r.GetByWorker(1)).ReturnsAsync([blocker1, blocker2]);

        // Act
        var result = await _sut.CreateRecurring(dto);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("All occurrences conflict with existing appointments");
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task CreateRecurring_WhenTheInsertLosesARace_ReturnsFailInsteadOfThrowing()
    {
        // Every week was free when checked, but another booking took one of
        // those exact times before the insert and the unique key refused it.
        // That exception used to escape and turn the whole series into a 500.
        var dto = MakeRecurringRequestDTO(repeatWeeks: 3);
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);
        _commitFailure = new ConcurrencyConflictException("duplicate key", new Exception("2601"));

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("just booked by someone else").And.Contain("nothing was booked");
        // Nothing was stored, so nothing is announced.
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task CreateRecurring_ChecksEveryWeekAndInsertsUnderOneHoldOfTheWorkersLock()
    {
        // A booking slipped in between two weekly checks is the same race as
        // in Create, so the lock is held from the first check to the commit.
        var (calendarReads, inserts) = RecordWhatIsHeld();

        var result = await _sut.CreateRecurring(MakeRecurringRequestDTO(repeatWeeks: 3));

        result.Success.Should().BeTrue();
        calendarReads.Should().HaveCount(3).And.OnlyContain(held => held == "appointments:worker:1");
        inserts.Should().HaveCount(3).And.OnlyContain(held => held == "appointments:worker:1");
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task CreateRecurring_LoadsTheWorkerCustomerAndServiceInsideTheLock()
    {
        // The lock starts each attempt from an empty change tracker. An entity
        // read before it and attached to an occurrence inside it would be
        // inserted as a new row (an IDENTITY_INSERT failure on Workers).
        var loadedUnder = new List<string?>();
        string? Held() => _heldLocks is null ? null : string.Join(",", _heldLocks);
        _workerRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Worker, object>>[]>()))
            .Callback(() => loadedUnder.Add(Held()))
            .ReturnsAsync(new Worker { Id = 1, Name = "John Barber" });
        _customerRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .Callback(() => loadedUnder.Add(Held()))
            .ReturnsAsync(new Customer { Id = 1, Name = "Jane Doe" });
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        var result = await _sut.CreateRecurring(MakeRecurringRequestDTO(repeatWeeks: 2));

        result.Success.Should().BeTrue();
        loadedUnder.Should().Equal("appointments:worker:1", "appointments:worker:1");
    }

    [Fact]
    public async Task CreateRecurring_WhenTheWorkersLockCannotBeTaken_LetsTheConflictThroughAs409()
    {
        _lockFailure = new ConcurrencyConflictException("lock timed out") { LockNotAcquired = true };

        var act = () => _sut.CreateRecurring(MakeRecurringRequestDTO());

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeTrue();
        ShouldHaveStagedNothing();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(13)]
    public async Task CreateRecurring_WhenRepeatWeeksOutOfRange_ReturnsFail(int repeatWeeks)
    {
        var dto = MakeRecurringRequestDTO(repeatWeeks: repeatWeeks);

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("RepeatWeeks must be between 1 and 12");
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateRecurring_WhenWorkerNotFound_ReturnsFail()
    {
        _workerRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Worker, object>>[]>()))
            .ReturnsAsync((Worker?)null);
        var dto = MakeRecurringRequestDTO();

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Worker not found");
    }

    [Fact]
    public async Task CreateRecurring_WhenCustomerNotFound_ReturnsFail()
    {
        _customerRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .ReturnsAsync((Customer?)null);
        var dto = MakeRecurringRequestDTO();

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Customer not found");
    }

    [Fact]
    public async Task CreateRecurring_WhenServiceNotFound_ReturnsFail()
    {
        _serviceRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync((Service?)null);
        var dto = MakeRecurringRequestDTO();

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Service not found");
    }

    // =========================
    // CHANGE STATUS (worker actions: start / complete / no-show)
    // =========================

    [Fact]
    public async Task ChangeStatus_ToCompleted_SetsCompletedAtAndPersists()
    {
        // Arrange
        var entity = MakeAppointment(1, Status.OnGoing);
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        // Act
        var result = await _sut.ChangeStatus(1, Status.Completed);

        // Assert
        result.Success.Should().BeTrue();
        result.Data!.Status.Should().Be(Status.Completed);
        entity.CompletedAt.Should().NotBeNull();
        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task ChangeStatus_ToOnGoing_DoesNotSetCompletedAt()
    {
        var entity = MakeAppointment(1, Status.Scheduled);
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        var result = await _sut.ChangeStatus(1, Status.OnGoing);

        result.Data!.Status.Should().Be(Status.OnGoing);
        entity.CompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task ChangeStatus_WhenNotFound_ReturnsNullData()
    {
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        var result = await _sut.ChangeStatus(99, Status.Completed);

        result.Success.Should().BeTrue();
        result.Data.Should().BeNull();
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // CHANGE STATUS — PUTTING A BOOKING BACK ON THE CALENDAR
    // =========================

    [Theory]
    [InlineData(Status.Cancelled, Status.Scheduled)]
    [InlineData(Status.Completed, Status.Scheduled)]
    [InlineData(Status.Deleted, Status.Scheduled)]
    [InlineData(Status.Cancelled, Status.OnGoing)]
    public async Task ChangeStatus_ReactivatingOntoATimeTakenSince_IsRefused(Status from, Status to)
    {
        // Let go of at 14:00, and a client has been booked at 14:15 since.
        // Putting it back would give the barber two clients from 14:15 to
        // 14:30, and the booking key, which only compares start times, would
        // not stop it: the status change used to save it unchecked.
        var booking = Booking(1, "14:00", status: from);
        SetupAppointments(booking);
        SetupCalendar(1, booking, Booking(99, "14:15"));

        var result = await _sut.ChangeStatus(1, to);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        booking.Status.Should().Be(from);
        _locksTaken.Should().Equal("appointments:worker:1");
        ShouldHaveStagedNothing();
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task ChangeStatus_ReactivatingOntoAFreeTime_ChecksAndWritesWhileHoldingTheWorkersLock()
    {
        var (calendarReads, writes) = RecordWhatIsHeld();
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        SetupAppointments(booking);

        var result = await _sut.ChangeStatus(1, Status.Scheduled);

        result.Success.Should().BeTrue();
        result.Data!.Status.Should().Be(Status.Scheduled);
        calendarReads.Should().NotBeEmpty().And.OnlyContain(held => held == "appointments:worker:1");
        writes.Should().Equal("appointments:worker:1");
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Theory]
    [InlineData(Status.Scheduled, Status.OnGoing)]
    [InlineData(Status.OnGoing, Status.Scheduled)]
    [InlineData(Status.Scheduled, Status.Cancelled)]
    [InlineData(Status.OnGoing, Status.Completed)]
    [InlineData(Status.Cancelled, Status.Completed)]
    public async Task ChangeStatus_ThatClaimsNoSlotTheBookingDidNotHold_IsNotChecked(Status from, Status to)
    {
        // Starting, finishing or cancelling a booking keeps or gives up a
        // slot it already held, so there is nothing to check — not even next
        // to an overlap already on the calendar, which must not block the
        // barber from starting the appointment in front of them.
        var booking = Booking(1, "14:00", status: from);
        SetupAppointments(booking);
        SetupCalendar(1, booking, Booking(99, "14:15"));

        var result = await _sut.ChangeStatus(1, to);

        result.Success.Should().BeTrue();
        result.Data!.Status.Should().Be(to);
        _appointmentRepo.Verify(r => r.GetByWorker(It.IsAny<int>()), Times.Never);
        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task ChangeStatus_Reactivating_WhenTheBookingChangedWorkerBeforeTheLock_ReturnsAConflictAndWritesNothing()
    {
        // Read with worker 1, so worker 1 is what was locked; by the time the
        // lock was granted the booking had been handed to worker 2.
        var handedOver = Booking(1, "14:00", workerId: 2, status: Status.Cancelled);
        _appointmentRepo
            .SetupSequence(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(Booking(1, "14:00", workerId: 1, status: Status.Cancelled))
            .ReturnsAsync(handedOver);

        var act = () => _sut.ChangeStatus(1, Status.Scheduled);

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeFalse();
        handedOver.Status.Should().Be(Status.Cancelled);
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task ChangeStatus_Reactivating_WhenTheWorkersLockCannotBeTaken_LetsTheConflictThroughAs409()
    {
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        SetupAppointments(booking);
        _lockFailure = new ConcurrencyConflictException("lock timed out") { LockNotAcquired = true };

        var act = () => _sut.ChangeStatus(1, Status.Scheduled);

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeTrue();
        booking.Status.Should().Be(Status.Cancelled);
        ShouldHaveStagedNothing();
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // =========================
    // UPDATE
    // =========================

    [Fact]
    public async Task Update_WhenAppointmentExists_ReturnsSuccessWithUpdatedData()
    {
        // Arrange
        var entity = MakeAppointment(1, Status.Scheduled);
        var dto = MakeRequestDTO(Status.OnGoing);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        // Act
        var result = await _sut.Update(1, dto, isStaff: true);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.Status.Should().Be(Status.OnGoing);

        _appointmentRepo.Verify(r =>
            r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);

        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Update_WhenTheCallerMayNotChangeStatus_KeepsTheStoredStatus()
    {
        // A customer rescheduling their own booking through PUT, with a body
        // that also claims it is Completed. The new time is applied; the
        // status is not.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        var dto = MakeRequestDTO(Status.Completed, DateTime.Parse("2026-07-11T10:00:00"));

        var result = await _sut.Update(1, dto, isStaff: false);

        result.Success.Should().BeTrue();
        entity.Status.Should().Be(Status.Scheduled);
        entity.CompletedAt.Should().BeNull();
        entity.ScheduledFor.Should().Be(DateTime.Parse("2026-07-11T10:00:00"));
        result.Data!.Status.Should().Be(Status.Scheduled);
    }

    [Fact]
    public async Task Update_ByTheBookingsCustomer_KeepsTheStoredCustomerWorkerAndService()
    {
        // Only the status used to be held back for a non-staff caller. The
        // customer could still PUT their booking onto another customer's
        // record (someone else's history, loyalty count and reminder emails),
        // to another barber, or to a cheaper service at the old price. /my
        // changes the time and nothing else, so nothing else is taken.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        entity.ServicePrice = 35m;
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 2, Name = "Beard", Duration = 20, Price = 5 });
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-11T10:00:00"));
        dto.CustomerId = 2;
        dto.WorkerId = 2;
        dto.ServiceId = 2;
        dto.ExtraDetails = "Running five minutes late";

        var result = await _sut.Update(1, dto, isStaff: false);

        result.Success.Should().BeTrue();
        entity.CustomerId.Should().Be(1);
        entity.WorkerId.Should().Be(1);
        entity.ServiceId.Should().Be(1);
        entity.ServicePrice.Should().Be(35m);
        // What the customer may change still changes.
        entity.ScheduledFor.Should().Be(DateTime.Parse("2026-07-11T10:00:00"));
        entity.ExtraDetails.Should().Be("Running five minutes late");
        // And only the calendar the booking is on was locked.
        _locksTaken.Should().Equal("appointments:worker:1");
    }

    [Fact]
    public async Task Update_ByTheBookingsCustomer_ChecksTheStoredWorkersCalendar_NotTheOneInTheBody()
    {
        // The time is checked against the worker the booking will actually
        // be with. Checking the body's worker instead would let a customer
        // name a free barber and land on a busy one.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T12:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        SetupExistingAppointment("14:00", 30); // worker 1 is busy at 14:00
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T14:00:00"));
        dto.WorkerId = 2; // worker 2 is free

        var result = await _sut.Update(1, dto, isStaff: false);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_ByStaff_MayMoveTheBookingToAnotherCustomerWorkerAndService()
    {
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 2, Name = "Beard", Duration = 20, Price = 20 });
        var dto = MakeRequestDTO(Status.OnGoing, DateTime.Parse("2026-07-10T14:00:00"));
        dto.CustomerId = 2;
        dto.WorkerId = 2;
        dto.ServiceId = 2;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
        entity.CustomerId.Should().Be(2);
        entity.WorkerId.Should().Be(2);
        entity.ServiceId.Should().Be(2);
        entity.ServicePrice.Should().Be(20m);
        entity.Status.Should().Be(Status.OnGoing);
    }

    [Fact]
    public async Task Update_WhenTheServiceChanges_RepricesAtTheNewServicesPrice()
    {
        // A different thing is now being sold, so the stored price must
        // describe it.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        entity.ServicePrice = 35m;
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 2, Name = "Beard", Duration = 20, Price = 20 });
        var dto = MakeRequestDTO(scheduledFor: entity.ScheduledFor);
        dto.ServiceId = 2;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
        entity.ServiceId.Should().Be(2);
        entity.ServicePrice.Should().Be(20m);
    }

    [Fact]
    public async Task Update_WhenTheServiceIsUnchanged_KeepsTheAgreedPrice()
    {
        // The service's price went up after booking. Editing the time or the
        // status must not silently charge the customer the new price.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        entity.ServicePrice = 30m;
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        var dto = MakeRequestDTO(Status.Completed, DateTime.Parse("2026-07-10T15:00:00"));

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
        entity.ServicePrice.Should().Be(30m);
    }

    [Fact]
    public async Task Update_RescheduleIntoOccupiedSlot_Fails()
    {
        // Arrange — appointment #1 being moved onto #99's slot at 14:00.
        var entity = MakeAppointment(1, Status.Scheduled);
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        SetupExistingAppointment("14:00", 30); // sets GetByWorker to [#99]
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T14:00:00"));

        var originalTime = entity.ScheduledFor;

        // Act
        var result = await _sut.Update(1, dto, isStaff: true);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        ShouldHaveStagedNothing();
        // Not even through the tracked entity: it is saved if it was edited.
        entity.ScheduledFor.Should().Be(originalTime);
    }

    [Fact]
    public async Task Update_RescheduleKeepingOwnSlot_Succeeds()
    {
        // Arrange — the appointment's own existing slot must not count as a
        // conflict against itself when only, say, the notes change.
        var entity = MakeAppointment(50, Status.Scheduled,
            DateTime.Parse("2026-07-10T14:00:00"));
        entity.Service = new Service { Id = 1, Name = "Haircut", Duration = 30, Price = 35 };
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                50,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _appointmentRepo
            .Setup(r => r.GetByWorker(1))
            .ReturnsAsync([entity]); // only itself on the calendar
        var dto = MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T14:00:00"));

        // Act
        var result = await _sut.Update(50, dto, isStaff: true);

        // Assert
        result.Success.Should().BeTrue();
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Update_ReadsTheCalendarAndWritesWhileHoldingTheWorkersLock()
    {
        // A reschedule is the same check-then-write as a booking, and raced
        // the same way: two bookings moved onto overlapping times of one
        // worker both found the time free.
        var (calendarReads, writes) = RecordWhatIsHeld();
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        var result = await _sut.Update(
            1, MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T16:00:00")), isStaff: true);

        result.Success.Should().BeTrue();
        calendarReads.Should().NotBeEmpty().And.OnlyContain(held => held == "appointments:worker:1");
        writes.Should().Equal("appointments:worker:1");
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Update_MovingTheBookingToAnotherWorker_LocksBothWorkers()
    {
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        var dto = MakeRequestDTO(scheduledFor: entity.ScheduledFor);
        dto.WorkerId = 2;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
        _locksTaken.Should().BeEquivalentTo("appointments:worker:1", "appointments:worker:2");
    }

    [Fact]
    public async Task Update_MovingTheBookingToAWorkerWhoIsBusyThen_Fails()
    {
        // Same time, different barber. Only a changed time used to be
        // checked, so this was saved and worker 2 had two clients at 14:00.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        var busy = MakeAppointment(99, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        busy.WorkerId = 2;
        busy.Service = new Service { Id = 9, Name = "Any", Duration = 30, Price = 10 };
        _appointmentRepo.Setup(r => r.GetByWorker(2)).ReturnsAsync([busy]);
        var dto = MakeRequestDTO(scheduledFor: entity.ScheduledFor);
        dto.WorkerId = 2;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        entity.WorkerId.Should().Be(1);
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_SwitchingToALongerServiceThatRunsIntoTheNextBooking_Fails()
    {
        // 14:00 for 30 minutes fits; the same start for 60 minutes runs into
        // the 14:30 client.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        SetupExistingAppointment("14:30", 30);
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 2, Name = "Cut and beard", Duration = 60, Price = 60 });
        var dto = MakeRequestDTO(scheduledFor: entity.ScheduledFor);
        dto.ServiceId = 2;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        entity.ServiceId.Should().Be(1);
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_ByStaff_PuttingACancelledBookingBackOntoATimeTakenSince_Fails()
    {
        // Staff set the status in a PUT, so a PUT reactivates a booking as
        // surely as the status endpoint does. Its time, worker and service
        // did not change, and only a change to one of those was checked, so
        // it was saved on top of the client booked at 14:15 since.
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        SetupAppointments(booking);
        SetupCalendar(1, booking, Booking(99, "14:15"));

        var result = await _sut.Update(
            1, MakeRequestDTO(Status.Scheduled, booking.ScheduledFor), isStaff: true);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("This time slot is no longer available");
        booking.Status.Should().Be(Status.Cancelled);
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_ByStaff_PuttingACancelledBookingBackOntoAFreeTime_Succeeds()
    {
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        SetupAppointments(booking);
        SetupCalendar(1, booking, Booking(99, "14:30"));

        var result = await _sut.Update(
            1, MakeRequestDTO(Status.Scheduled, booking.ScheduledFor), isStaff: true);

        result.Success.Should().BeTrue();
        booking.Status.Should().Be(Status.Scheduled);
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task Update_WhenTheBookingChangedWorkerBeforeTheLock_ReturnsAConflictAndWritesNothing()
    {
        // Read with worker 1, but by the time the lock on worker 1 was granted
        // another request had moved it to worker 2, whose calendar this
        // request does not hold.
        _appointmentRepo
            .SetupSequence(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00")))
            .ReturnsAsync(() =>
            {
                var moved = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
                moved.WorkerId = 2;
                return moved;
            });

        var act = () => _sut.Update(
            1, MakeRequestDTO(scheduledFor: DateTime.Parse("2026-07-10T16:00:00")), isStaff: true);

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeFalse();
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_WhenTheWorkersLockCannotBeTaken_LetsTheConflictThroughAs409()
    {
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(MakeAppointment(1));
        _lockFailure = new ConcurrencyConflictException("lock timed out") { LockNotAcquired = true };

        var act = () => _sut.Update(1, MakeRequestDTO(), isStaff: true);

        await act.Should().ThrowAsync<ConcurrencyConflictException>();
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_WhenTheNewServiceDoesNotExist_LeavesTheBookingUnedited()
    {
        // RunLockedAsync saves whatever is staged when the operation returns,
        // and a tracked entity counts as staged once edited. The service is
        // therefore looked up before the body is mapped onto the booking.
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        var dto = MakeRequestDTO(Status.OnGoing, DateTime.Parse("2026-07-10T14:00:00"));
        dto.ServiceId = 404;
        dto.ExtraDetails = "edited";

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Service not found");
        entity.ServiceId.Should().Be(1);
        entity.Status.Should().Be(Status.Scheduled);
        entity.ExtraDetails.Should().NotBe("edited");
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task Update_WhenStatusChangesToCompleted_SetsCompletedAt()
    {
        // Arrange
        var entity = MakeAppointment(1, Status.OnGoing);
        entity.CompletedAt = null;
        var dto = MakeRequestDTO(Status.Completed);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        // Act
        await _sut.Update(1, dto, isStaff: true);

        // Assert
        entity.CompletedAt.Should().NotBeNull();
        entity.CompletedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Update_WhenAlreadyCompleted_DoesNotOverwriteCompletedAt()
    {
        // Arrange
        var completedAt = DateTime.UtcNow.AddHours(-1);
        var entity = MakeAppointment(1, Status.Completed);
        entity.CompletedAt = completedAt;
        var dto = MakeRequestDTO(Status.Completed);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        // Act
        await _sut.Update(1, dto, isStaff: true);

        // Assert
        entity.CompletedAt.Should().Be(completedAt);
    }

    [Fact]
    public async Task Update_WhenAppointmentNotFound_ReturnsSuccessWithNullData()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        // Act
        var result = await _sut.Update(99, MakeRequestDTO(), isStaff: true);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeNull();

        _appointmentRepo.Verify(r =>
            r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // DELETE
    // =========================

    [Fact]
    public async Task Delete_WhenAppointmentNotFound_ReturnsFail()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        // Act
        var result = await _sut.Delete(99);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Appointment not found");
    }

    [Theory]
    [InlineData(Status.Cancelled, "Already cancelled")]
    [InlineData(Status.Completed, "Completed cannot be cancelled")]
    [InlineData(Status.Deleted, "Already deleted")]
    public async Task Delete_WhenAppointmentHasInvalidStatus_ReturnsFail(
        Status status, string expectedError)
    {
        // Arrange
        var entity = MakeAppointment(1, status);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        // Act
        var result = await _sut.Delete(1);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be(expectedError);

        _appointmentRepo.Verify(r =>
            r.VirtualDelete(It.IsAny<Appointment>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Theory]
    [InlineData(Status.Scheduled)]
    [InlineData(Status.OnGoing)]
    public async Task Delete_WhenAppointmentIsCancellable_CancelsSuccessfully(Status status)
    {
        // Arrange
        var entity = MakeAppointment(1, status);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        _appointmentRepo
            .Setup(r => r.VirtualDelete(It.IsAny<Appointment>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _sut.Delete(1);

        // Assert
        result.Success.Should().BeTrue();

        _appointmentRepo.Verify(r =>
            r.VirtualDelete(It.Is<Appointment>(a => a.Id == 1)),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task Delete_WhenCancelled_NotifiesTheWaitlistForThatWorkerAndDay()
    {
        var scheduledFor = DateTime.Parse("2026-08-01T14:00:00");
        var entity = MakeAppointment(1, Status.Scheduled, scheduledFor);
        entity.WorkerId = 7;

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _appointmentRepo.Setup(r => r.VirtualDelete(It.IsAny<Appointment>())).Returns(Task.CompletedTask);

        await _sut.Delete(1);

        _waitlist.Verify(w => w.NotifyWaitlistForAsync(7, scheduledFor), Times.Once);
    }

    [Fact]
    public async Task Delete_WhenWaitlistNotificationThrows_StillReturnsSuccess()
    {
        var entity = MakeAppointment(1, Status.Scheduled);
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _appointmentRepo.Setup(r => r.VirtualDelete(It.IsAny<Appointment>())).Returns(Task.CompletedTask);
        _waitlist.Setup(w => w.NotifyWaitlistForAsync(It.IsAny<int>(), It.IsAny<DateTime>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var result = await _sut.Delete(1);

        // The cancellation already committed — a notification hiccup must not
        // surface as a failed cancel.
        result.Success.Should().BeTrue();
    }

    // =========================
    // FILTERS
    // =========================

    [Fact]
    public async Task GetByDateRange_ReturnsAppointmentsWithinRange()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync([MakeAppointment(1)]);

        // Act
        var result = await _sut.GetByDateRange(
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow.AddDays(1));

        // Assert
        result.Should().HaveCount(1);
    }

    [Fact]
    public async Task GetByWorker_ReturnsAppointmentsForWorker()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync([MakeAppointment(1), MakeAppointment(2)]);

        // Act
        var result = await _sut.GetByWorker(1);

        // Assert
        result.Should().HaveCount(2);
        result.All(r => r.WorkerId == 1).Should().BeTrue();
    }

    [Fact]
    public async Task GetByCustomer_ReturnsAppointmentsForCustomer()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync([MakeAppointment(1)]);

        // Act
        var result = await _sut.GetByCustomer(1);

        // Assert
        result.Should().HaveCount(1);
        result[0].CustomerId.Should().Be(1);
    }

    [Fact]
    public async Task GetByService_ReturnsAppointmentsForService()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync([MakeAppointment(1)]);

        // Act
        var result = await _sut.GetByService(1);

        // Assert
        result.Should().HaveCount(1);
        result[0].ServiceId.Should().Be(1);
    }

    [Fact]
    public async Task GetByStatus_ReturnsAppointmentsWithMatchingStatus()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, bool>>>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync([MakeAppointment(1, Status.Scheduled), MakeAppointment(2, Status.Scheduled)]);

        // Act
        var result = await _sut.GetByStatus(Status.Scheduled);

        // Assert
        result.Should().HaveCount(2);
        result.All(r => r.Status == Status.Scheduled).Should().BeTrue();
    }

    // =========================
    // DELAY APPOINTMENTS
    // =========================

    [Fact]
    public async Task DelayAppointments_WithEmptyList_ReturnsFail()
    {
        // Act
        var result = await _sut.DelayAppointments([], TimeSpan.FromHours(1));

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("No appointments provided");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task DelayAppointments_WithZeroTime_ReturnsFail()
    {
        // Act
        var result = await _sut.DelayAppointments([1], TimeSpan.Zero);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Delay time must be greater than zero");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task DelayAppointments_WithValidIds_ReturnsSuccessWithUpdatedAppointments()
    {
        // Arrange
        var scheduledFor = DateTime.UtcNow.AddDays(1);
        var entity = MakeAppointment(1, scheduledFor: scheduledFor);
        var delay = TimeSpan.FromHours(2);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        // Act
        var result = await _sut.DelayAppointments([1], delay);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
        entity.ScheduledFor.Should().Be(scheduledFor.Add(delay));
        entity.LastUpdatedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));

        _appointmentRepo.Verify(r =>
            r.Update(
                It.Is<Appointment>(a => a.Id == 1),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);

        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task DelayAppointments_WhenIdNotFound_SkipsAndReturnsOnlyFound()
    {
        // Arrange
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        // Act
        var result = await _sut.DelayAppointments([99], TimeSpan.FromHours(1));

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeEmpty();

        _appointmentRepo.Verify(r =>
            r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Never);
    }

    [Fact]
    public async Task DelayAppointments_WithMultipleIds_DelaysAllFound()
    {
        // Arrange
        var entity1 = MakeAppointment(1);
        var entity2 = MakeAppointment(2);
        var delay = TimeSpan.FromMinutes(30);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity1);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity2);

        // Act
        var result = await _sut.DelayAppointments([1, 2], delay);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(2);

        _appointmentRepo.Verify(r =>
            r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Exactly(2));

        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    // =========================
    // DELAY APPOINTMENTS — THE CALENDAR AND THE LOCKS
    // =========================

    [Fact]
    public async Task DelayAppointments_IntoABookingOutsideTheBatch_RefusesTheWholeBatchAndMovesNothing()
    {
        // 14:00 and 15:00, half an hour each, delayed by half an hour. The
        // first lands on a free 14:30; the second would run from 15:30 to
        // 16:00, into the client at 15:45, who is not being moved. Different
        // start times, so the booking key never saw it — the delay used to
        // check nothing, and moved both.
        var first = Booking(1, "14:00");
        var second = Booking(2, "15:00");
        SetupAppointments(first, second);
        SetupCalendar(1, first, second, Booking(99, "15:45"));

        var result = await _sut.DelayAppointments([1, 2], TimeSpan.FromMinutes(30));

        result.Success.Should().BeFalse();
        result.Error.Should().Be(
            "Appointment 2 would move to 2026-07-10 15:30 and overlap appointment 99 at 2026-07-10 15:45, so nothing was delayed.");
        // Not even the first one, which had room: a half-delayed day is worse
        // than one that was not delayed at all.
        first.ScheduledFor.Should().Be(At("14:00"));
        second.ScheduledFor.Should().Be(At("15:00"));
        ShouldHaveStagedNothing();
        _locksTaken.Should().Equal("appointments:worker:1");
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task DelayAppointments_BackToBackBookingsInTheBatch_MoveTogether()
    {
        // 14:00 and 14:30 delayed by half an hour: the first lands on the time
        // the second is leaving. They move as one, so that is not a clash —
        // refusing it would make "the barber is running late" impossible on
        // any full afternoon. The second now ends at 15:30, where the next
        // client, who is not moving, starts; touching is not overlapping.
        var first = Booking(1, "14:00");
        var second = Booking(2, "14:30");
        SetupAppointments(first, second);
        SetupCalendar(1, first, second, Booking(99, "15:30"));

        var result = await _sut.DelayAppointments([1, 2], TimeSpan.FromMinutes(30));

        result.Success.Should().BeTrue();
        result.Data!.Select(a => a.ScheduledFor).Should().Equal(At("14:30"), At("15:00"));
        first.ScheduledFor.Should().Be(At("14:30"));
        second.ScheduledFor.Should().Be(At("15:00"));
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1");
    }

    [Fact]
    public async Task DelayAppointments_ChecksAndMovesWhileHoldingTheLockOfEveryWorkerInTheBatch()
    {
        // A delay is a check-then-write like a reschedule, and races like
        // one: a booking made between the check and the commit is not seen.
        // So every calendar the batch touches is locked before it is read.
        var (calendarReads, writes) = RecordWhatIsHeld();
        SetupAppointments(Booking(1, "14:00", workerId: 1), Booking(2, "14:00", workerId: 2));

        var result = await _sut.DelayAppointments([1, 2], TimeSpan.FromMinutes(30));

        result.Success.Should().BeTrue();
        const string both = "appointments:worker:1,appointments:worker:2";
        calendarReads.Should().NotBeEmpty().And.OnlyContain(held => held == both);
        writes.Should().Equal(both, both);
        ShouldHaveBeenWrittenUnderLock("appointments:worker:1", "appointments:worker:2");
    }

    [Fact]
    public async Task DelayAppointments_ChecksEachBookingAgainstItsOwnWorkersCalendar()
    {
        // Both at 14:00, with different barbers. Only worker 2 has a client
        // at 14:45, so it is worker 2's booking that cannot move to 14:30.
        var withWorker1 = Booking(1, "14:00", workerId: 1);
        var withWorker2 = Booking(2, "14:00", workerId: 2);
        SetupAppointments(withWorker1, withWorker2);
        SetupCalendar(1, withWorker1);
        SetupCalendar(2, withWorker2, Booking(99, "14:45", workerId: 2));

        var result = await _sut.DelayAppointments([1, 2], TimeSpan.FromMinutes(30));

        result.Success.Should().BeFalse();
        result.Error.Should().Be(
            "Appointment 2 would move to 2026-07-10 14:30 and overlap appointment 99 at 2026-07-10 14:45, so nothing was delayed.");
        withWorker1.ScheduledFor.Should().Be(At("14:00"));
        withWorker2.ScheduledFor.Should().Be(At("14:00"));
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task DelayAppointments_MovesBookingsThatHoldNoSlotWithoutCheckingThem()
    {
        // A cancelled booking in the batch is moved as it always was, onto a
        // taken time if that is where the delay puts it: it holds no slot, so
        // it cannot clash. And a cancelled booking left where it is does not
        // block an active one.
        var cancelled = Booking(1, "14:00", status: Status.Cancelled);
        var active = Booking(2, "16:00");
        SetupAppointments(cancelled, active);
        SetupCalendar(1,
            cancelled, active,
            Booking(98, "14:30"),
            Booking(99, "16:30", status: Status.Cancelled));

        var result = await _sut.DelayAppointments([1, 2], TimeSpan.FromMinutes(30));

        result.Success.Should().BeTrue();
        cancelled.ScheduledFor.Should().Be(At("14:30"));
        active.ScheduledFor.Should().Be(At("16:30"));
    }

    [Fact]
    public async Task DelayAppointments_WhenAnIdIsListedTwice_MovesThatBookingOnce()
    {
        // Listed twice, it used to be moved twice — to a time no check had
        // looked at, since the check is made for one delay.
        var booking = Booking(1, "14:00");
        SetupAppointments(booking);

        var result = await _sut.DelayAppointments([1, 1], TimeSpan.FromMinutes(30));

        result.Success.Should().BeTrue();
        result.Data.Should().ContainSingle();
        booking.ScheduledFor.Should().Be(At("14:30"));
    }

    [Fact]
    public async Task DelayAppointments_WhenABookingChangedWorkerBeforeTheLock_ReturnsAConflictAndMovesNothing()
    {
        // Read with worker 1, so worker 1 is what was locked; by the time the
        // lock was granted the booking had been handed to worker 2, whose
        // calendar this request does not hold.
        var handedOver = Booking(1, "14:00", workerId: 2);
        _appointmentRepo
            .SetupSequence(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(Booking(1, "14:00", workerId: 1))
            .ReturnsAsync(handedOver);

        var act = () => _sut.DelayAppointments([1], TimeSpan.FromMinutes(30));

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeFalse();
        _locksTaken.Should().Equal("appointments:worker:1");
        handedOver.ScheduledFor.Should().Be(At("14:00"));
        ShouldHaveStagedNothing();
    }

    [Fact]
    public async Task DelayAppointments_WhenAWorkersLockCannotBeTaken_LetsTheConflictThroughAs409()
    {
        // "Busy, try again", not "taken": it reaches the global handler's 409.
        var booking = Booking(1, "14:00");
        SetupAppointments(booking);
        _lockFailure = new ConcurrencyConflictException("lock timed out") { LockNotAcquired = true };

        var act = () => _sut.DelayAppointments([1], TimeSpan.FromMinutes(30));

        (await act.Should().ThrowAsync<ConcurrencyConflictException>())
            .Which.LockNotAcquired.Should().BeTrue();
        booking.ScheduledFor.Should().Be(At("14:00"));
        ShouldHaveStagedNothing();
        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    // =========================
    // CANCEL APPOINTMENTS
    // =========================

    [Fact]
    public async Task CancelAppointments_WithEmptyList_ReturnsFail()
    {
        // Act
        var result = await _sut.CancelAppointments([]);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("No appointments provided");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task CancelAppointments_WithValidIds_ReturnsSuccessWithCancelledList()
    {
        // Arrange
        var entity1 = MakeAppointment(1);
        var entity2 = MakeAppointment(2);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity1);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity2);

        // Act
        var result = await _sut.CancelAppointments([1, 2]);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(2);
        result.Data![0].Status.Should().Be(Status.Cancelled);
        result.Data![1].Status.Should().Be(Status.Cancelled);

        _appointmentRepo.Verify(r =>
            r.Update(
                It.Is<Appointment>(a => a.Status == Status.Cancelled),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Exactly(2));

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task CancelAppointments_NotifiesTheWaitlistForEachFreedWorker()
    {
        var entity = MakeAppointment(1);
        entity.WorkerId = 7;
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        await _sut.CancelAppointments([1]);

        _waitlist.Verify(w => w.NotifyWaitlistForAsync(7, entity.ScheduledFor), Times.Once);
    }

    [Fact]
    public async Task CancelAppointments_WhenIdNotFound_SkipsAndReturnsOnlyFound()
    {
        // Arrange
        var entity = MakeAppointment(1);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        _appointmentRepo
            .Setup(r => r.GetByIdAsync(99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        // Act
        var result = await _sut.CancelAppointments([1, 99]);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().HaveCount(1);
        result.Data![0].Status.Should().Be(Status.Cancelled);

        _appointmentRepo.Verify(r =>
            r.Update(
                It.Is<Appointment>(a => a.Status == Status.Cancelled),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    // AppointmentRequestDTO.Status was the plain enum, so a staff PUT that
    // left status out was read as its default, Scheduled: a completed booking
    // went back on the calendar, out of the revenue and the loyalty count,
    // and lost its CompletedAt. An omitted status now keeps the booking's.
    // Built from JSON, as the API binds it.
    [Theory]
    [InlineData(Status.Completed)]
    [InlineData(Status.Cancelled)]
    [InlineData(Status.Deleted)]
    [InlineData(Status.OnGoing)]
    public async Task Update_ByStaff_WhenTheBodyLeavesStatusOut_KeepsIt(Status status)
    {
        var booking = Booking(1, "14:00", status: status);
        booking.CompletedAt = status == Status.OnGoing ? null : EarlierEnding;
        SetupAppointments(booking);
        var dto = System.Text.Json.JsonSerializer.Deserialize<AppointmentRequestDTO>(
            """{ "workerId": 1, "customerId": 1, "serviceId": 1, "scheduledFor": "2026-07-10T14:00:00", "extraDetails": "Bring the beard oil" }""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
        booking.Status.Should().Be(status);
        booking.CompletedAt.Should().Be(status == Status.OnGoing ? null : EarlierEnding);
        booking.ExtraDetails.Should().Be("Bring the beard oil", "the rest of the body is still applied");
    }

    // The notes, like the status: a body that leaves them out keeps them,
    // whoever sends it, while the rest of the body still applies. They used
    // to default to an empty string, so any PUT without them wiped the notes.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_WhenTheBodyLeavesTheNotesOut_KeepsThem(bool isStaff)
    {
        var booking = Booking(1, "14:00");
        booking.ExtraDetails = "Allergic to the blue shampoo";
        SetupAppointments(booking);
        SetupCalendar(1, booking);
        var dto = System.Text.Json.JsonSerializer.Deserialize<AppointmentRequestDTO>(
            """{ "workerId": 1, "customerId": 1, "serviceId": 1, "scheduledFor": "2026-07-10T15:00:00", "status": 0 }""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;

        var result = await _sut.Update(1, dto, isStaff);

        result.Success.Should().BeTrue();
        booking.ScheduledFor.Should().Be(At("15:00"), "the rest of the body is still applied");
        booking.ExtraDetails.Should().Be("Allergic to the blue shampoo");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_WhenTheBodySendsEmptyNotes_ClearsThem(bool isStaff)
    {
        var booking = Booking(1, "14:00");
        booking.ExtraDetails = "Allergic to the blue shampoo";
        SetupAppointments(booking);
        var dto = MakeRequestDTO(scheduledFor: At("14:00"));
        dto.ExtraDetails = "";

        var result = await _sut.Update(1, dto, isStaff);

        result.Success.Should().BeTrue();
        booking.ExtraDetails.Should().BeEmpty();
    }

    [Fact]
    public async Task Create_WhenTheBodyLeavesTheNotesOut_StoresEmptyNotes()
    {
        // The column is NOT NULL: a null mapped onto the new booking would
        // fail the insert, not just read oddly.
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        var result = await _sut.Create(MakeRequestDTO());

        result.Success.Should().BeTrue();
        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.Is<Appointment>(a => a.ExtraDetails == string.Empty),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Once);
    }

    // A booking that has already ended is skipped, as a Completed one always
    // was: left as it is, not returned, and no waitlist told about it. A
    // Deleted one used to be cancelled again, its CompletedAt restamped with
    // now, so it lost when it was really called off.
    [Theory]
    [InlineData(Status.Deleted)]
    [InlineData(Status.Cancelled)]
    [InlineData(Status.Completed)]
    public async Task CancelAppointments_SkipsABookingThatHasAlreadyEnded(Status status)
    {
        var ended = Booking(1, "14:00", status: status);
        ended.CompletedAt = EarlierEnding;
        SetupAppointments(ended);

        var result = await _sut.CancelAppointments([1]);

        result.Success.Should().BeTrue();
        result.Data.Should().BeEmpty();
        ended.Status.Should().Be(status);
        ended.CompletedAt.Should().Be(EarlierEnding);
        _appointmentRepo.Verify(r =>
            r.Update(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Never);
        _waitlist.Verify(w => w.NotifyWaitlistForAsync(It.IsAny<int>(), It.IsAny<DateTime>()), Times.Never);
    }

    [Fact]
    public async Task CancelAppointments_WithADeletedBookingInTheBatch_CancelsOnlyTheOthers()
    {
        var scheduled = Booking(1, "14:00", workerId: 7);
        var deleted = Booking(2, "15:00", workerId: 8, status: Status.Deleted);
        deleted.CompletedAt = EarlierEnding;
        SetupAppointments(scheduled, deleted);

        var result = await _sut.CancelAppointments([1, 2]);

        result.Data.Should().ContainSingle().Which.Id.Should().Be(1);
        scheduled.Status.Should().Be(Status.Cancelled);
        ShouldBeNow(scheduled.CompletedAt);
        deleted.Status.Should().Be(Status.Deleted);
        deleted.CompletedAt.Should().Be(EarlierEnding);
        _waitlist.Verify(w => w.NotifyWaitlistForAsync(7, scheduled.ScheduledFor), Times.Once);
        _waitlist.Verify(w => w.NotifyWaitlistForAsync(8, It.IsAny<DateTime>()), Times.Never);
    }

    // =========================
    // PAST-TIME GUARD
    // =========================

    // The service owns this rule, not AppointmentRequestValidator: the
    // validator's old "must be a future date" rule never ran, and when it
    // did it compared against DateTime.UtcNow, which is the wrong clock —
    // ScheduledFor is naive wall-clock in the shop's zone. Booking a slot
    // that had already gone by returned 201.

    [Fact]
    public async Task Create_WhenSlotAlreadyPassed_Fails()
    {
        var dto = MakeRequestDTO(scheduledFor: _now.AddHours(-1));

        var result = await _sut.Create(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("already passed");
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task Create_UsesShopClockNotUtc()
    {
        // The shop runs ahead of UTC (Auckland is +13 in summer), so a slot
        // can be past locally while still "future" against UtcNow. Comparing
        // to UTC accepted a whole day of gone-by slots.
        _now = DateTime.UtcNow.AddHours(13);
        var dto = MakeRequestDTO(scheduledFor: DateTime.UtcNow.AddHours(2));

        var result = await _sut.Create(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("already passed");
    }

    [Fact]
    public async Task CreateRecurring_WhenTheSeriesStartsInThePast_Fails()
    {
        // Two of the three weeks would still be in the future; the series is
        // refused anyway rather than quietly starting a week late.
        var dto = MakeRecurringRequestDTO(scheduledFor: _now.AddDays(-1), repeatWeeks: 3);

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("already passed");
        _appointmentRepo.Verify(r =>
            r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()),
            Times.Never);
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task CreateRecurring_UsesShopClockNotUtc()
    {
        // Same trap as Create: the shop is thirteen hours ahead of UTC, so a
        // start two hours from now in UTC terms is already gone locally.
        _now = DateTime.UtcNow.AddHours(13);
        var dto = MakeRecurringRequestDTO(scheduledFor: DateTime.UtcNow.AddHours(2));

        var result = await _sut.CreateRecurring(dto);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("already passed");
    }

    [Fact]
    public async Task Update_RescheduleIntoThePast_Fails()
    {
        var existing = MakeAppointment(1);
        existing.ScheduledFor = _now.AddDays(1);
        _appointmentRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(existing);

        var dto = MakeRequestDTO(scheduledFor: _now.AddHours(-2));
        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("already passed");
    }

    [Fact]
    public async Task Update_OfAPastAppointmentWithoutMovingIt_StillSucceeds()
    {
        // Marking a finished appointment Completed or No-show happens after
        // its time has passed. Only *moving* one into the past is refused.
        var past = _now.AddHours(-3);
        var existing = MakeAppointment(1);
        existing.ScheduledFor = past;
        _appointmentRepo.Setup(r => r.GetByIdAsync(1, It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(existing);

        var dto = MakeRequestDTO(scheduledFor: past);
        dto.Status = Status.Completed;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
    }

    // =========================
    // AFTER THE COMMIT
    // =========================
    [Fact]
    public async Task Create_WhenRedisIsDownAfterTheCommit_StillReportsTheBooking()
    {
        // The booking is committed before the cache is touched. Reporting a
        // failure here invited the customer to book again.
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .ThrowsAsync(new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect, "Redis is down"));
        _appointmentRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Appointment>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment a,
                System.Linq.Expressions.Expression<Func<Appointment, object>>[] _) => a);

        var result = await _sut.Create(MakeRequestDTO());

        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        _notifications.Verify(n => n.PublishAsync("appointments", "AppointmentsChanged"), Times.Once);
    }

    // =========================
    // UPDATE — CACHED REVIEWS
    // =========================
    // A review names its service through the appointment it reviews, so the
    // cached reviews change when a booking moves to another service — and
    // only then.
    [Fact]
    public async Task Update_WhenTheServiceChanges_AlsoRefreshesTheCachedReviews()
    {
        var entity = MakeAppointment(1, Status.Completed, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);
        _serviceRepo
            .Setup(r => r.GetByIdAsync(
                2,
                It.IsAny<System.Linq.Expressions.Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(new Service { Id = 2, Name = "Beard", Duration = 20, Price = 20 });
        var dto = MakeRequestDTO(Status.Completed, entity.ScheduledFor);
        dto.ServiceId = 2;

        var result = await _sut.Update(1, dto, isStaff: true);

        result.Success.Should().BeTrue();
        _redis.Verify(r => r.InvalidateByPrefixAsync("reviews"), Times.Once);
        _notifications.Verify(n => n.PublishAsync("reviews", "ReviewsChanged"), Times.Once);
    }

    [Fact]
    public async Task Update_WhenTheServiceIsUnchanged_LeavesTheCachedReviewsAlone()
    {
        var entity = MakeAppointment(1, Status.Scheduled, DateTime.Parse("2026-07-10T14:00:00"));
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(entity);

        var result = await _sut.Update(1, MakeRequestDTO(Status.Completed, entity.ScheduledFor), isStaff: true);

        result.Success.Should().BeTrue();
        _redis.Verify(r => r.InvalidateByPrefixAsync("appointments"), Times.Once);
        _redis.Verify(r => r.InvalidateByPrefixAsync("reviews"), Times.Never);
        _notifications.Verify(n => n.PublishAsync("reviews", It.IsAny<string>()), Times.Never);
    }

    // =========================
    // COMPLETEDAT ON A BOOKING PUT BACK
    // =========================
    // CompletedAt records when a booking ended — completed, cancelled or
    // deleted. Put back on the calendar, it has not ended, and the next
    // completion must record its own date rather than keep the old one.
    private static readonly DateTime EarlierEnding = new(2026, 06, 20, 9, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(Status.Cancelled, Status.Scheduled)]
    [InlineData(Status.Completed, Status.Scheduled)]
    [InlineData(Status.Deleted, Status.Scheduled)]
    [InlineData(Status.Cancelled, Status.OnGoing)]
    public async Task ChangeStatus_PuttingABookingBack_ClearsCompletedAt(Status from, Status to)
    {
        var booking = Booking(1, "14:00", status: from);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        var result = await _sut.ChangeStatus(1, to);

        result.Success.Should().BeTrue();
        booking.CompletedAt.Should().BeNull();
        result.Data!.CompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task ChangeStatus_CompletingABookingThatWasPutBack_RecordsTheNewCompletionDate()
    {
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        await _sut.ChangeStatus(1, Status.Scheduled);
        await _sut.ChangeStatus(1, Status.Completed);

        booking.CompletedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task ChangeStatus_BetweenTwoEndings_KeepsCompletedAt()
    {
        // Not put back on the calendar, so this is not the change this
        // clears the date for.
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        await _sut.ChangeStatus(1, Status.Deleted);

        booking.CompletedAt.Should().Be(EarlierEnding);
    }

    [Theory]
    [InlineData(Status.Cancelled, Status.Scheduled)]
    [InlineData(Status.Completed, Status.OnGoing)]
    [InlineData(Status.Deleted, Status.Scheduled)]
    public async Task Update_ByStaff_PuttingABookingBack_ClearsCompletedAt(Status from, Status to)
    {
        var booking = Booking(1, "14:00", status: from);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        var result = await _sut.Update(1, MakeRequestDTO(to, booking.ScheduledFor), isStaff: true);

        result.Success.Should().BeTrue();
        booking.Status.Should().Be(to);
        booking.CompletedAt.Should().BeNull();
    }

    [Fact]
    public async Task Update_ByStaff_EditingABookingThatStaysCancelled_KeepsCompletedAt()
    {
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);
        var dto = MakeRequestDTO(Status.Cancelled, booking.ScheduledFor);
        dto.ExtraDetails = "Called to say sorry";

        await _sut.Update(1, dto, isStaff: true);

        booking.CompletedAt.Should().Be(EarlierEnding);
    }

    // =========================
    // COMPLETEDAT ON A COMPLETION
    // =========================
    // A booking that becomes Completed ended when it was completed, whatever
    // it was before. A completion used to stamp only an empty CompletedAt,
    // so a booking cancelled (CompletedAt = the cancellation) and then
    // marked done — the client came after all — kept the cancellation's date
    // as the day of its visit. CompletedAt is UTC everywhere it is written.

    private static void ShouldBeNow(DateTime? completedAt) =>
        completedAt.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));

    [Theory]
    [InlineData(Status.Cancelled)]
    [InlineData(Status.Deleted)]
    // Active bookings carry no date, but one left by an ending from before
    // put-back bookings cleared it must not survive a completion either.
    [InlineData(Status.Scheduled)]
    [InlineData(Status.OnGoing)]
    public async Task ChangeStatus_CompletingABooking_RecordsTheTimeOfCompletion(Status from)
    {
        var booking = Booking(1, "14:00", status: from);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        var result = await _sut.ChangeStatus(1, Status.Completed);

        result.Success.Should().BeTrue();
        booking.Status.Should().Be(Status.Completed);
        ShouldBeNow(booking.CompletedAt);
        ShouldBeNow(result.Data!.CompletedAt);
    }

    [Fact]
    public async Task ChangeStatus_CompletingABookingAlreadyCompleted_KeepsItsDate()
    {
        // Not a second completion: it ended when it was first completed.
        var booking = Booking(1, "14:00", status: Status.Completed);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        await _sut.ChangeStatus(1, Status.Completed);

        booking.CompletedAt.Should().Be(EarlierEnding);
    }

    [Theory]
    [InlineData(Status.Cancelled)]
    [InlineData(Status.Deleted)]
    [InlineData(Status.Scheduled)]
    [InlineData(Status.OnGoing)]
    public async Task Update_ByStaff_CompletingABooking_RecordsTheTimeOfCompletion(Status from)
    {
        var booking = Booking(1, "14:00", status: from);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        var result = await _sut.Update(1, MakeRequestDTO(Status.Completed, booking.ScheduledFor), isStaff: true);

        result.Success.Should().BeTrue();
        booking.Status.Should().Be(Status.Completed);
        ShouldBeNow(booking.CompletedAt);
    }

    [Fact]
    public async Task Update_ByStaff_CompletedAtInTheBody_IsNotWhatIsStored()
    {
        // The date is the server's record of when the booking ended, so a
        // date in the body is not taken for it, even on the change that
        // sets it.
        var booking = Booking(1, "14:00", status: Status.Cancelled);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);
        var dto = MakeRequestDTO(Status.Completed, booking.ScheduledFor);
        dto.CompletedAt = new DateTime(2020, 01, 01, 0, 0, 0, DateTimeKind.Utc);

        await _sut.Update(1, dto, isStaff: true);

        ShouldBeNow(booking.CompletedAt);
    }

    // =========================
    // COMPLETEDAT ON A CANCELLATION
    // =========================
    // For a cancellation, CompletedAt is when the booking was called off:
    // CancelAppointments and VirtualDelete stamp it as they do it. The same
    // holds now when a status change (the worker portal's no-show is
    // Cancelled) or a staff PUT calls a booking off.

    [Theory]
    [InlineData(Status.Scheduled, Status.Cancelled)]
    [InlineData(Status.OnGoing, Status.Cancelled)]
    [InlineData(Status.Scheduled, Status.Deleted)]
    public async Task ChangeStatus_CallingOffABookingOnTheCalendar_RecordsWhen(Status from, Status to)
    {
        var booking = Booking(1, "14:00", status: from);
        SetupAppointments(booking);

        var result = await _sut.ChangeStatus(1, to);

        result.Success.Should().BeTrue();
        ShouldBeNow(booking.CompletedAt);
        ShouldBeNow(result.Data!.CompletedAt);
    }

    [Theory]
    [InlineData(Status.Cancelled)]
    [InlineData(Status.Deleted)]
    public async Task ChangeStatus_CallingOffACompletedBooking_RecordsWhenNotTheCompletion(Status to)
    {
        // The completion did not stand; the date it left is not when the
        // booking was called off.
        var booking = Booking(1, "14:00", status: Status.Completed);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        await _sut.ChangeStatus(1, to);

        ShouldBeNow(booking.CompletedAt);
    }

    [Fact]
    public async Task ChangeStatus_FromDeletedToCancelled_KeepsCompletedAt()
    {
        // The other direction of BetweenTwoEndings: the same ending, renamed.
        var booking = Booking(1, "14:00", status: Status.Deleted);
        booking.CompletedAt = EarlierEnding;
        SetupAppointments(booking);

        await _sut.ChangeStatus(1, Status.Cancelled);

        booking.CompletedAt.Should().Be(EarlierEnding);
    }

    [Theory]
    [InlineData(Status.Scheduled, Status.Cancelled)]
    [InlineData(Status.Completed, Status.Cancelled)]
    [InlineData(Status.OnGoing, Status.Deleted)]
    public async Task Update_ByStaff_CallingOffABooking_RecordsWhen(Status from, Status to)
    {
        var booking = Booking(1, "14:00", status: from);
        booking.CompletedAt = from == Status.Completed ? EarlierEnding : null;
        SetupAppointments(booking);

        var result = await _sut.Update(1, MakeRequestDTO(to, booking.ScheduledFor), isStaff: true);

        result.Success.Should().BeTrue();
        booking.Status.Should().Be(to);
        ShouldBeNow(booking.CompletedAt);
    }
}
