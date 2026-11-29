using AutoMapper;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Domain.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;

namespace BarberShop.Application.Services;

public class AppointmentsService : BaseService, IAppointmentsService
{
    // =========================
    // OBSERVABILITY
    // =========================
    private static readonly ActivitySource _activitySource =
        new("BarberShop.AppointmentsService");

    private static readonly Meter _meter =
        new("BarberShop.AppointmentsService");

    private static readonly Counter<long> _appointmentsCreated =
        _meter.CreateCounter<long>(
            "barbershop.appointments.created",
            description: "Total number of appointments created");

    private static readonly Counter<long> _appointmentsCancelled =
        _meter.CreateCounter<long>(
            "barbershop.appointments.cancelled",
            description: "Total number of appointments cancelled");

    private static readonly Counter<long> _appointmentsDelayed =
        _meter.CreateCounter<long>(
            "barbershop.appointments.delayed",
            description: "Total number of appointments delayed");

    private static readonly Histogram<double> _operationDuration =
        _meter.CreateHistogram<double>(
            "barbershop.appointments.operation_duration",
            unit: "ms",
            description: "Duration of appointment operations");

    // =========================
    // DEPENDENCIES
    // =========================
    private readonly IUnitOfWork _uow;
    private readonly IMapper _mapper;
    private readonly ILogger<AppointmentsService> _logger;
    private readonly IWaitlistService _waitlist;
    private readonly IShopClock _clock;

    public AppointmentsService(
        IUnitOfWork uow,
        IMapper mapper,
        IRedisService redis,
        INotificationPublisher notifications,
        ILogger<AppointmentsService> logger,
        IWaitlistService waitlist,
        IShopClock clock) : base(redis, notifications, logger)
    {
        _uow = uow;
        _mapper = mapper;
        _logger = logger;
        _waitlist = waitlist;
        _clock = clock;
    }

    /// <summary>
    /// Rejects a time that has already gone by in the shop's own clock.
    ///
    /// Here and not in AppointmentRequestValidator, which once carried it and
    /// never ran it — booking a slot in the past returned 201. That rule also
    /// compared against DateTime.UtcNow, which is wrong here for the same
    /// reason the availability grid was: ScheduledFor is naive wall-clock in
    /// the shop's zone, so comparing it to UTC is off by the shop's offset —
    /// thirteen hours for the seeded Auckland shop, enough to accept a whole
    /// day of past slots.
    /// </summary>
    private string? PastTimeError(DateTime scheduledFor) =>
        scheduledFor <= _clock.Now
            ? "That time has already passed. Pick a later slot."
            : null;

    // =========================
    // GET ALL
    // =========================
    public async Task<List<AppointmentResponseDTO>> GetAllAsync()
    {
        using var span = _activitySource.StartActivity("GetAllAppointments");

        _logger.LogInformation("Fetching all appointments");

        var result = await GetCachedAsync(
            "appointments:all",
            async () => _mapper.Map<List<AppointmentResponseDTO>>(
                await _uow.Appointments.GetAllAsync(
                    null,
                    q => q.OrderByDescending(a => a.ScheduledFor),
                    a => a.Customer,
                    a => a.Worker,
                    a => a.Service))
        );

        var count = result?.Count ?? 0;
        span?.SetTag("appointments.count", count);
        _logger.LogInformation("Fetched {Count} appointments", count);

        return result ?? [];
    }

    // =========================
    // GET ALL PAGED
    // =========================
    public async Task<PagedResult<AppointmentResponseDTO>> GetAllAsync(PaginationParams pagination)
    {
        using var span = _activitySource.StartActivity("GetAllAppointmentsPaged");
        span?.SetTag("pagination.page", pagination.Page);
        span?.SetTag("pagination.pageSize", pagination.PageSize);

        _logger.LogInformation(
            "Fetching appointments page {Page} (size {PageSize})",
            pagination.Page, pagination.PageSize);

        var paged = await _uow.Appointments.GetPagedAsync(
            pagination,
            filter: null,
            orderBy: q => q.OrderByDescending(a => a.ScheduledFor),
            a => a.Customer,
            a => a.Worker,
            a => a.Service);

        var mapped = PagedResult<AppointmentResponseDTO>.Create(
            _mapper.Map<List<AppointmentResponseDTO>>(paged.Items),
            paged.TotalCount,
            pagination);

        span?.SetTag("appointments.totalCount", mapped.TotalCount);
        span?.SetTag("appointments.totalPages", mapped.TotalPages);

        _logger.LogInformation(
            "Fetched page {Page}/{TotalPages} ({TotalCount} total appointments)",
            mapped.Page, mapped.TotalPages, mapped.TotalCount);

        return mapped;
    }

    // =========================
    // GET BY ID
    // =========================
    public async Task<AppointmentResponseDTO?> GetByIdAsync(int id)
    {
        using var span = _activitySource.StartActivity("GetAppointmentById");
        span?.SetTag("appointment.id", id);

        _logger.LogInformation("Fetching appointment {AppointmentId}", id);

        var result = await GetCachedAsync(
            $"appointments:{id}",
            async () =>
            {
                var entity = await _uow.Appointments.GetByIdAsync(id,
                    a => a.Customer,
                    a => a.Worker,
                    a => a.Service);

                return entity == null ? null : _mapper.Map<AppointmentResponseDTO>(entity);
            }
        );

        if (result == null)
            _logger.LogWarning("Appointment {AppointmentId} not found", id);

        return result;
    }

    // =========================
    // CREATE
    // =========================
    public async Task<Result<AppointmentResponseDTO>> Create(AppointmentRequestDTO dto)
    {
        using var span = _activitySource.StartActivity("CreateAppointment");
        span?.SetTag("appointment.workerId", dto.WorkerId);
        span?.SetTag("appointment.customerId", dto.CustomerId);
        span?.SetTag("appointment.serviceId", dto.ServiceId);
        span?.SetTag("appointment.scheduledFor", dto.ScheduledFor.ToString("o"));

        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation(
            "Creating appointment for CustomerId {CustomerId} with WorkerId {WorkerId} on {ScheduledFor}",
            dto.CustomerId, dto.WorkerId, dto.ScheduledFor);

        // A slot that has already gone by cannot be booked, however the
        // request arrives. The grid stops offering it, but the grid is not
        // the rule.
        if (PastTimeError(dto.ScheduledFor) is { } pastError)
        {
            _logger.LogWarning(
                "Appointment creation rejected — {ScheduledFor} is in the past (shop time {Now})",
                dto.ScheduledFor, _clock.Now);
            return Result<AppointmentResponseDTO>.Fail(pastError);
        }

        // Double-booking is stopped in three layers, because each covers
        // something the others cannot.
        //
        // The read inside the lock (HasConflictAsync) rejects *overlaps* — a
        // 30-minute service at 11:00 blocks 11:15 — which no database key can
        // express. On its own it cannot stop a race: it used to be a plain
        // read followed by a write, and at READ COMMITTED two simultaneous
        // requests both saw the slot free before either inserted, so both
        // were accepted and a barber had two clients in the same half hour.
        // Spacing the requests by a few milliseconds hid it, which is why it
        // survived manual testing.
        //
        // The lock closes that race. Every booking write that puts an
        // appointment on a worker's calendar here — this one, a recurring
        // series, a reschedule, a delay, a status change that puts a
        // cancelled booking back — first takes an exclusive lock on that
        // worker's calendar (WorkerCalendarLock) and holds it until its
        // write is committed. A second request for the same worker waits, and
        // reads the calendar only once the first booking is in it, so a
        // 60-minute booking at 10:00 and a 30-minute one at 10:30 arriving
        // together can no longer both pass the read. Bookings for different
        // workers never wait for each other. That is why the check, the price
        // lookup and the Add all happen inside the delegate: anything read
        // before the lock may already be stale by the time it is granted.
        //
        // An application lock rather than a serializable transaction around
        // the same check and insert, which was tried first: its range locks
        // were taken shared and then both requests wanted them exclusive, so
        // bookings for *different* times of the same worker deadlocked each
        // other, and six of eight parallel bookings for free slots were
        // refused. The application lock is exclusive from the start, so the
        // second request simply queues behind the first.
        //
        // The unique index on (WorkerId, ScheduledFor) over active bookings
        // stays as the backstop for writes that do not take the lock — a
        // hand-written SQL fix, or a write path added later that forgets to:
        // two active bookings for the same worker at the same start time
        // still cannot both land. Infrastructure translates that duplicate-key
        // error into ConcurrencyConflictException, caught below.
        Result<Appointment> booking;
        try
        {
            booking = await _uow.RunLockedAsync([WorkerCalendarLock(dto.WorkerId)], async () =>
            {
                if (await HasConflictAsync(dto.WorkerId, dto.ServiceId, dto.ScheduledFor))
                {
                    _logger.LogWarning(
                        "Appointment creation rejected — slot taken for WorkerId {WorkerId} at {ScheduledFor}",
                        dto.WorkerId, dto.ScheduledFor);
                    return Result<Appointment>.Fail("This time slot is no longer available");
                }

                // The price is read once, here, and stored on the booking. See
                // Appointment.ServicePrice for why reports cannot read it live.
                var service = await _uow.Services.GetByIdAsync(dto.ServiceId);
                if (service is null)
                {
                    _logger.LogWarning(
                        "Appointment creation rejected — ServiceId {ServiceId} does not exist",
                        dto.ServiceId);
                    return Result<Appointment>.Fail("Service not found");
                }

                var created = _mapper.Map<Appointment>(dto);
                created.ServicePrice = service.Price;

                // A new booking is always Scheduled, whatever the body says.
                // This endpoint is anonymous, and the status used to be mapped
                // straight from the request, so anyone could create a booking
                // that was already Completed — counted as revenue and as a
                // loyalty visit, and open to a review — without the
                // appointment ever happening. Neither the booking page nor the
                // admin create form sends anything else.
                created.Status = Status.Scheduled;

                await _uow.Appointments.AddAsync(created);
                return Result<Appointment>.Ok(created);
            });
        }
        catch (ConcurrencyConflictException ex) when (!ex.LockNotAcquired)
        {
            // The backstop index refused the insert: a writer that does not
            // take the worker's lock put an active booking at this exact start
            // time just before the commit.
            //
            // A lock that could not be taken in time is deliberately not
            // caught. It means "busy", not "taken" — the slot may well be
            // free — so it goes on to the global handler's 409, which tells
            // the client to try again rather than to pick another time.
            _logger.LogWarning(
                "Appointment creation lost a race for WorkerId {WorkerId} at {ScheduledFor}",
                dto.WorkerId, dto.ScheduledFor);
            return Result<AppointmentResponseDTO>.Fail("This time slot is no longer available");
        }

        if (!booking.Success)
            return Result<AppointmentResponseDTO>.Fail(booking.Error!);

        // The response is mapped from it only below, after RunLockedAsync has
        // returned: the database assigns the new booking's id at the commit.
        var entity = booking.Data!;

        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        stopwatch.Stop();

        span?.SetTag("appointment.id", entity.Id);
        _appointmentsCreated.Add(1,
            new TagList
            {
                { "worker.id",  dto.WorkerId  },
                { "service.id", dto.ServiceId }
            });
        _operationDuration.Record(
            stopwatch.Elapsed.TotalMilliseconds,
            new TagList { { "operation", "create" } });

        _logger.LogInformation(
            "Appointment {AppointmentId} created in {ElapsedMs}ms",
            entity.Id, stopwatch.Elapsed.TotalMilliseconds);

        return Result<AppointmentResponseDTO>.Ok(_mapper.Map<AppointmentResponseDTO>(entity));
    }

    // =========================
    // CREATE RECURRING
    // =========================
    // Books up to RepeatWeeks occurrences 7 days apart under one RecurrenceId.
    // Each occurrence is validated independently against HasConflictAsync —
    // weekly spacing means occurrences can never overlap each other, only a
    // pre-existing booking — so a conflicting week is skipped rather than
    // failing the whole series.
    public async Task<Result<RecurringAppointmentResultDTO>> CreateRecurring(RecurringAppointmentRequestDTO dto)
    {
        using var span = _activitySource.StartActivity("CreateRecurringAppointments");
        span?.SetTag("appointment.workerId", dto.WorkerId);
        span?.SetTag("appointment.repeatWeeks", dto.RepeatWeeks);

        if (dto.RepeatWeeks < 1 || dto.RepeatWeeks > 12)
            return Result<RecurringAppointmentResultDTO>.Fail("RepeatWeeks must be between 1 and 12");

        // The same guard Create and Update apply; without it a series could
        // start last week and fill the calendar with bookings that never had
        // a chance of happening. Only the first occurrence can be in the past
        // — the rest are later by whole weeks — and a series whose start has
        // gone by is refused outright rather than silently starting a week
        // later than the customer asked for.
        if (PastTimeError(dto.ScheduledFor) is { } pastError)
        {
            _logger.LogWarning(
                "Recurring appointment creation rejected — {ScheduledFor} is in the past (shop time {Now})",
                dto.ScheduledFor, _clock.Now);
            return Result<RecurringAppointmentResultDTO>.Fail(pastError);
        }

        var recurrenceId = Guid.NewGuid();

        // One lock for the whole series, held from the first week's check to
        // the commit of the last week's insert: every occurrence is with the
        // same worker, and a booking slipped in between two weekly checks is
        // exactly the race the lock exists to stop. See Create for the rest.
        Result<SeriesPlan> plan;
        try
        {
            plan = await _uow.RunLockedAsync([WorkerCalendarLock(dto.WorkerId)], async () =>
            {
                // Resolved once per attempt, inside the lock: needed to
                // validate the ids are real and to attach to every occurrence
                // so the response mapping (WorkerName / CustomerName /
                // ServiceName) doesn't depend on EF change-tracker fixup
                // picking them up by accident. Not before the lock either: the
                // lock starts from an empty change tracker, and an entity
                // loaded outside it would be inserted as a new row once
                // attached to an occurrence.
                var worker = await _uow.Workers.GetByIdAsync(dto.WorkerId);
                if (worker == null)
                    return Result<SeriesPlan>.Fail("Worker not found");

                var customer = await _uow.Customers.GetByIdAsync(dto.CustomerId);
                if (customer == null)
                    return Result<SeriesPlan>.Fail("Customer not found");

                var service = await _uow.Services.GetByIdAsync(dto.ServiceId);
                if (service == null)
                    return Result<SeriesPlan>.Fail("Service not found");

                var toCreate = new List<Appointment>();
                var skipped = new List<DateTime>();

                for (var i = 0; i < dto.RepeatWeeks; i++)
                {
                    var occurrenceDate = dto.ScheduledFor.AddDays(7 * i);

                    if (await HasConflictAsync(dto.WorkerId, dto.ServiceId, occurrenceDate))
                    {
                        skipped.Add(occurrenceDate);
                        continue;
                    }

                    toCreate.Add(new Appointment
                    {
                        WorkerId = dto.WorkerId,
                        Worker = worker,
                        CustomerId = dto.CustomerId,
                        Customer = customer,
                        ServiceId = dto.ServiceId,
                        Service = service,
                        ScheduledFor = occurrenceDate,
                        Status = Status.Scheduled,
                        ExtraDetails = dto.ExtraDetails,
                        RecurrenceId = recurrenceId,
                        // Every occurrence is priced at today's price, which is
                        // the price the customer was quoted for the series.
                        ServicePrice = service.Price,
                    });
                }

                if (toCreate.Count == 0)
                {
                    _logger.LogWarning(
                        "Recurring appointment creation rejected — every occurrence conflicted for WorkerId {WorkerId}",
                        dto.WorkerId);
                    return Result<SeriesPlan>.Fail("All occurrences conflict with existing appointments");
                }

                foreach (var entity in toCreate)
                    await _uow.Appointments.AddAsync(entity);

                return Result<SeriesPlan>.Ok(new SeriesPlan(toCreate, skipped));
            });
        }
        catch (ConcurrencyConflictException ex) when (!ex.LockNotAcquired)
        {
            // The backstop index refused one of these exact times, taken by a
            // writer that does not hold the worker's lock. The whole series is
            // one commit, so nothing was stored — a retry re-runs the check,
            // which now sees the taken week and skips it like any other
            // conflict. A lock that could not be taken is left to the global
            // 409, as in Create.
            _logger.LogWarning(
                "Recurring appointment creation lost a race for WorkerId {WorkerId} starting {ScheduledFor}",
                dto.WorkerId, dto.ScheduledFor);
            return Result<RecurringAppointmentResultDTO>.Fail(
                "One of these times was just booked by someone else, so nothing was booked. Please try again.");
        }

        if (!plan.Success)
            return Result<RecurringAppointmentResultDTO>.Fail(plan.Error!);

        var (toCreate, skipped) = plan.Data!;

        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        _appointmentsCreated.Add(toCreate.Count,
            new TagList
            {
                { "worker.id",  dto.WorkerId  },
                { "service.id", dto.ServiceId },
                { "recurring",  true          },
            });

        _logger.LogInformation(
            "Recurring series {RecurrenceId} created {Created}/{Requested} occurrences for WorkerId {WorkerId}",
            recurrenceId, toCreate.Count, dto.RepeatWeeks, dto.WorkerId);

        return Result<RecurringAppointmentResultDTO>.Ok(new RecurringAppointmentResultDTO
        {
            RecurrenceId = recurrenceId,
            Created = _mapper.Map<List<AppointmentResponseDTO>>(toCreate),
            SkippedDates = skipped,
        });
    }

    // What CreateRecurring's locked delegate hands back: the occurrences it
    // staged (ids are assigned when the lock's transaction commits) and the
    // weeks it skipped.
    private sealed record SeriesPlan(List<Appointment> Created, List<DateTime> Skipped);

    /// <summary>
    /// The lock a write takes before it reads a worker's calendar to decide
    /// whether a booking fits, and holds until that booking is committed.
    /// One key per worker, so bookings with different barbers never wait for
    /// each other. See the comment in Create.
    /// </summary>
    private static string WorkerCalendarLock(int workerId) => $"appointments:worker:{workerId}";

    // Returns true when a proposed booking for [scheduledFor, +serviceDuration)
    // overlaps any active (Scheduled/OnGoing) appointment of the same worker.
    // excludeAppointmentId lets an update ignore the row being edited.
    // Only call it while holding WorkerCalendarLock(workerId): outside the
    // lock its answer can be out of date before the write it guards lands.
    private async Task<bool> HasConflictAsync(
        int workerId, int serviceId, DateTime scheduledFor, int? excludeAppointmentId = null)
    {
        var service = await _uow.Services.GetByIdAsync(serviceId);
        if (service == null)
            return false; // Missing service is validated elsewhere.

        var existing = await _uow.Appointments.GetByWorker(workerId) ?? [];

        return FirstOverlap(
            existing, scheduledFor, service.Duration,
            excludeAppointmentId is { } excluded ? [excluded] : []) is not null;
    }

    // The earliest active appointment in calendar that a booking for
    // [start, start + durationMinutes) would overlap, skipping excludedIds;
    // null when there is none. The one overlap rule, shared by every write
    // that puts a booking on a calendar. An appointment whose service was not
    // loaded is taken to be durationMinutes long.
    private static Appointment? FirstOverlap(
        IEnumerable<Appointment> calendar, DateTime start, int durationMinutes,
        IReadOnlyCollection<int> excludedIds)
    {
        var end = start.AddMinutes(durationMinutes);

        // Two half-open intervals [a,b) and [c,d) overlap iff a < d && c < b.
        return calendar
            .Where(a =>
                !excludedIds.Contains(a.Id) &&
                IsActive(a.Status) &&
                start < a.ScheduledFor.AddMinutes(a.Service?.Duration ?? durationMinutes) &&
                a.ScheduledFor < end)
            .OrderBy(a => a.ScheduledFor)
            .FirstOrDefault();
    }

    // Scheduled and OnGoing bookings hold their slot; Completed, Cancelled
    // and Deleted ones have let it go. The same line the booking key's filter
    // draws ([AppointmentStatus] IN (0, 1)).
    private static bool IsActive(Status status) => status is Status.Scheduled or Status.OnGoing;

    /// <summary>
    /// What CompletedAt is once a booking goes from <paramref name="from"/>
    /// to <paramref name="to"/>, given what it was.
    ///
    /// CompletedAt is when the booking ended: completed, or called off —
    /// cancelled or deleted, which CancelAppointments and VirtualDelete stamp
    /// with the moment they do it. UTC, like every write of it.
    /// </summary>
    private static DateTime? CompletedAtAfter(Status from, Status to, DateTime? completedAt)
    {
        // Put back on the calendar, so it has not ended: the earlier
        // ending's date goes, and a later ending records its own.
        if (!IsActive(from) && IsActive(to))
            return null;

        if (to == Status.Completed)
        {
            // Completed now, from anything else: now is when it ended. A
            // completion used to stamp only an empty CompletedAt, so a
            // booking cancelled on Monday and marked done on Friday — the
            // client turned up after all — kept Monday, the date of an
            // ending that did not stand, as the day of its visit.
            //
            // Already completed and being edited: it ended when it was
            // completed, and keeps that date.
            return from == Status.Completed ? completedAt ?? DateTime.UtcNow : DateTime.UtcNow;
        }

        if (IsCalledOff(to) && !IsCalledOff(from))
        {
            // Called off now — from the calendar, or from a completion that
            // did not stand: now is when it ended, as the cancel endpoints
            // record it. A no-show marked from the worker portal (Cancelled
            // through ChangeStatus) or a cancellation saved from the admin
            // form used to leave no date at all, and one made from Completed
            // kept the completion's.
            return DateTime.UtcNow;
        }

        // Unchanged, still active, or moved between Cancelled and Deleted —
        // the same ending under another name, which keeps its date.
        return completedAt;
    }

    private static bool IsCalledOff(Status status) => status is Status.Cancelled or Status.Deleted;

    // =========================
    // UPDATE
    // =========================
    public async Task<Result<AppointmentResponseDTO>> Update(
        int id, AppointmentRequestDTO dto, bool isStaff)
    {
        using var span = _activitySource.StartActivity("UpdateAppointment");
        span?.SetTag("appointment.id", id);
        span?.SetTag("appointment.newStatus", dto.Status.ToString());

        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation(
            "Updating appointment {AppointmentId} to status {Status}",
            id, dto.Status);

        // Read once before locking, only to learn which worker the booking is
        // with now. Everything that decides the outcome is read again under
        // the lock.
        var current = await _uow.Appointments.GetByIdAsync(id);

        if (current == null)
        {
            _logger.LogWarning("Appointment {AppointmentId} not found for update", id);
            return Result<AppointmentResponseDTO>.Ok(null);
        }

        var lockedWorkerId = current.WorkerId;
        var statusBefore = current.Status;

        // Staff (an admin, or the barber the booking is with) may change
        // anything on it. The booking's own customer may PUT it too — /my
        // reschedules through this endpoint — but what they are moving is
        // *their* booking with *this* barber for *this* service: the portal
        // offers a new date and time, nothing else, and sends the stored
        // worker, service and customer back as they are. So for them only the
        // time and the notes are taken from the body; see the mapping below.
        // Hence also which calendar a customer's reschedule lands on: the one
        // the booking is already on, whatever the body names.
        var targetWorkerId = isStaff ? dto.WorkerId : lockedWorkerId;

        // A reschedule checks the target worker's calendar and then writes
        // to it, the same check-then-write Create does, and it races the same
        // way: two requests moving bookings onto overlapping times of one
        // worker both found the slot free. So it takes that worker's lock.
        // When the booking moves to another worker, both workers are locked;
        // RunLockedAsync takes the keys in one fixed order, so a move from A
        // to B and one from B to A cannot each hold one and wait for the
        // other.
        // Whether the save moved the booking to another service. Set by the
        // attempt that commits; reset by each, since a retry starts over.
        var serviceChanged = false;

        var outcome = await _uow.RunLockedAsync(
            [WorkerCalendarLock(lockedWorkerId), WorkerCalendarLock(targetWorkerId)],
            async () =>
            {
                serviceChanged = false;

                var entity = await _uow.Appointments.GetByIdAsync(id);

                if (entity == null)
                    return Result<Appointment?>.Ok(null);

                // Someone moved this booking to another worker between the
                // read above and the lock, so the calendar it is on now is one
                // this request does not hold. Answered as the conflict it is
                // — the global handler's 409 says to refresh and try again —
                // rather than guessed at.
                if (entity.WorkerId != lockedWorkerId)
                    throw new ConcurrencyConflictException(
                        $"Appointment {id} moved from worker {lockedWorkerId} to {entity.WorkerId} while this update waited for its lock.");

                // The service this booking will have once saved (its worker is
                // targetWorkerId): the body's for staff, the stored one for
                // anyone else.
                var serviceId = isStaff ? dto.ServiceId : entity.ServiceId;

                // Only when the time actually moves. Admins legitimately update
                // a past appointment to mark it Completed or No-show, and that
                // must keep working — what is refused is moving one *into* the
                // past.
                if (dto.ScheduledFor != entity.ScheduledFor &&
                    PastTimeError(dto.ScheduledFor) is { } pastError)
                {
                    _logger.LogWarning(
                        "Appointment {AppointmentId} reschedule rejected — {ScheduledFor} is in the past (shop time {Now})",
                        id, dto.ScheduledFor, _clock.Now);
                    return Result<Appointment?>.Fail(pastError);
                }

                // The booking lands on a different stretch of a calendar when
                // its time moves, but just as much when it moves to another
                // worker or to a service of another length. Only the first
                // used to be checked, so an admin could hand a booking to a
                // barber who was busy at that hour, or swap a 30-minute cut
                // for a 90-minute one that ran into the next client, and both
                // were saved. Exclude this appointment so its own current slot
                // never counts as a conflict against itself.
                var slotMoves =
                    dto.ScheduledFor != entity.ScheduledFor ||
                    targetWorkerId != entity.WorkerId ||
                    serviceId != entity.ServiceId;

                // Staff also set the status (a customer's PUT keeps it), and a
                // cancelled, completed or deleted booking set back to
                // Scheduled or OnGoing claims its slot again without moving at
                // all, as through ChangeStatus. That went unchecked here, so a
                // PUT could put it back on top of a client booked into the
                // slot since. A status the body leaves out is kept, so it
                // reactivates nothing.
                var reactivates =
                    isStaff && !IsActive(entity.Status) &&
                    dto.Status is { } requestedStatus && IsActive(requestedStatus);

                if ((slotMoves || reactivates) &&
                    await HasConflictAsync(targetWorkerId, serviceId, dto.ScheduledFor, id))
                {
                    _logger.LogWarning(
                        "Appointment {AppointmentId} reschedule rejected — slot taken at {ScheduledFor}",
                        id, dto.ScheduledFor);
                    return Result<Appointment?>.Fail("This time slot is no longer available");
                }

                // Looked up before anything is mapped onto the tracked entity:
                // a refusal from here must not leave a half-edited booking
                // staged, since whatever is staged when the delegate returns
                // is saved.
                Service? newService = null;
                if (serviceId != entity.ServiceId)
                {
                    newService = await _uow.Services.GetByIdAsync(serviceId);
                    if (newService is null)
                    {
                        _logger.LogWarning(
                            "Appointment update rejected — ServiceId {ServiceId} does not exist",
                            serviceId);
                        return Result<Appointment?>.Fail("Service not found");
                    }
                }

                // As stored, before the body is mapped over it: what
                // CompletedAt does depends on where the status came from.
                var storedStatus = entity.Status;

                if (isStaff)
                {
                    _mapper.Map(dto, entity);
                }
                else
                {
                    // The customer's reschedule: the new time, and the notes,
                    // which are theirs. Copied field by field rather than
                    // mapped and then partly undone, so a field added to the
                    // request later is not editable by customers by default.
                    //
                    // Everything else in the body is ignored. The status,
                    // because it is the shop's record of what happened —
                    // Completed counts as revenue and a loyalty visit and
                    // opens a review. The worker and the service, because the
                    // portal never changes them (see above). And the customer
                    // above all: with it a customer could move their booking
                    // onto someone else's customer record — into another
                    // person's history, loyalty count and reminder emails.
                    // Ignored rather than refused, so a reschedule built from
                    // a slightly stale copy of the booking still goes through.
                    if (dto.CustomerId != entity.CustomerId ||
                        dto.WorkerId != entity.WorkerId ||
                        dto.ServiceId != entity.ServiceId ||
                        (dto.Status is { } askedStatus && askedStatus != entity.Status))
                    {
                        _logger.LogWarning(
                            "Appointment {AppointmentId} update kept customer {CustomerId}, worker {WorkerId}, service {ServiceId} and status {Status} — the caller asked for {RequestedCustomerId}, {RequestedWorkerId}, {RequestedServiceId} and {RequestedStatus} but may only change the time",
                            id, entity.CustomerId, entity.WorkerId, entity.ServiceId, entity.Status,
                            dto.CustomerId, dto.WorkerId, dto.ServiceId, dto.Status);
                    }

                    entity.ScheduledFor = dto.ScheduledFor;
                    // Omitted notes are kept, as on a staff update.
                    if (dto.ExtraDetails is not null)
                        entity.ExtraDetails = dto.ExtraDetails;
                }

                // Moved to a different service, so a different thing is being
                // sold and the stored price no longer describes it. Left alone
                // otherwise: an admin editing a status or a time must not
                // silently reprice a booking the customer already agreed to.
                if (newService is not null)
                    entity.ServicePrice = newService.Price;

                // Never mapped from the body: it follows the status, the same
                // way as in ChangeStatus.
                entity.CompletedAt = CompletedAtAfter(storedStatus, entity.Status, entity.CompletedAt);

                serviceChanged = newService is not null;

                _uow.Appointments.Update(entity);
                return Result<Appointment?>.Ok(entity);
            });

        if (!outcome.Success)
            return Result<AppointmentResponseDTO>.Fail(outcome.Error!);

        if (outcome.Data is not { } entity)
        {
            // Read before the lock, gone by the time it was granted.
            _logger.LogWarning("Appointment {AppointmentId} not found for update", id);
            return Result<AppointmentResponseDTO>.Ok(null!);
        }

        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        // A review names the service through the appointment it reviews, so
        // moving a reviewed booking to another service changes the cached
        // reviews too. Only then: every booking write invalidating the
        // reviews would make each open reviews page refetch on every booking.
        if (serviceChanged)
            await InvalidateAndNotifyAsync("reviews", "ReviewsChanged");

        stopwatch.Stop();

        _operationDuration.Record(
            stopwatch.Elapsed.TotalMilliseconds,
            new TagList { { "operation", "update" } });

        _logger.LogInformation(
            "Appointment {AppointmentId} updated from {PreviousStatus} to {NewStatus} in {ElapsedMs}ms",
            id, statusBefore, entity.Status, stopwatch.Elapsed.TotalMilliseconds);

        return Result<AppointmentResponseDTO>.Ok(_mapper.Map<AppointmentResponseDTO>(entity));
    }

    // =========================
    // CHANGE STATUS
    // =========================
    // Focused status transition for the worker portal (start / complete /
    // no-show) without requiring the full appointment payload. Completing an
    // appointment records when it was done (CompletedAtAfter).
    public async Task<Result<AppointmentResponseDTO>> ChangeStatus(int id, Status status)
    {
        using var span = _activitySource.StartActivity("ChangeAppointmentStatus");
        span?.SetTag("appointment.id", id);
        span?.SetTag("appointment.newStatus", status.ToString());

        var entity = await _uow.Appointments.GetByIdAsync(id);

        if (entity == null)
        {
            _logger.LogWarning("Appointment {AppointmentId} not found for status change", id);
            return Result<AppointmentResponseDTO>.Ok(null);
        }

        void Apply(Appointment target)
        {
            // CompletedAt follows the status: see CompletedAtAfter.
            var from = target.Status;
            target.Status = status;
            target.CompletedAt = CompletedAtAfter(from, status, target.CompletedAt);

            _uow.Appointments.Update(target);
        }

        // Cancelled, completed or deleted, and made Scheduled or OnGoing
        // again: the booking takes its slot back, and since it let go of it
        // someone may have been booked into it — at the same start time,
        // which the booking key refuses, or at 14:15 against a 14:00 booking,
        // which it does not. That is a booking like any other, so it is
        // checked like one, under the worker's lock (see Create). It used to
        // be saved unchecked. Every other transition keeps or gives up a slot
        // the booking already held, and needs neither.
        if (!IsActive(entity.Status) && IsActive(status))
        {
            var lockedWorkerId = entity.WorkerId;

            var outcome = await _uow.RunLockedAsync([WorkerCalendarLock(lockedWorkerId)], async () =>
            {
                // Everything read again under the lock: the read above only
                // said which worker to lock.
                var current = await _uow.Appointments.GetByIdAsync(id);

                if (current == null)
                    return Result<Appointment?>.Ok(null);

                // Handed to another worker between the read above and the
                // lock: a calendar this request does not hold. A conflict, as
                // in Update.
                if (current.WorkerId != lockedWorkerId)
                    throw new ConcurrencyConflictException(
                        $"Appointment {id} moved from worker {lockedWorkerId} to {current.WorkerId} while this status change waited for its lock.");

                // Decided on what is stored now. If someone else put the
                // booking back first, theirs was the check that claimed the
                // slot, and this is an active-to-active change like any other.
                if (!IsActive(current.Status) &&
                    await HasConflictAsync(current.WorkerId, current.ServiceId, current.ScheduledFor, id))
                {
                    _logger.LogWarning(
                        "Appointment {AppointmentId} status change to {Status} rejected — slot taken at {ScheduledFor}",
                        id, status, current.ScheduledFor);
                    return Result<Appointment?>.Fail("This time slot is no longer available");
                }

                Apply(current);
                return Result<Appointment?>.Ok(current);
            });

            if (!outcome.Success)
                return Result<AppointmentResponseDTO>.Fail(outcome.Error!);

            if (outcome.Data is null)
            {
                // Read before the lock, gone by the time it was granted.
                _logger.LogWarning("Appointment {AppointmentId} not found for status change", id);
                return Result<AppointmentResponseDTO>.Ok(null!);
            }

            entity = outcome.Data;
        }
        else
        {
            Apply(entity);
            await _uow.SaveAsync();
        }

        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        _logger.LogInformation(
            "Appointment {AppointmentId} status changed to {Status}", id, status);

        return Result<AppointmentResponseDTO>.Ok(_mapper.Map<AppointmentResponseDTO>(entity));
    }

    // =========================
    // DELETE (Virtual)
    // =========================
    public async Task<Result<AppointmentResponseDTO>> Delete(int id)
    {
        using var span = _activitySource.StartActivity("DeleteAppointment");
        span?.SetTag("appointment.id", id);

        _logger.LogInformation("Cancelling appointment {AppointmentId}", id);

        var entity = await _uow.Appointments.GetByIdAsync(id);

        if (entity == null)
        {
            _logger.LogWarning("Appointment {AppointmentId} not found", id);
            return Result<AppointmentResponseDTO>.Fail("Appointment not found");
        }

        if (entity.Status == Status.Cancelled)
        {
            _logger.LogWarning("Appointment {AppointmentId} already cancelled", id);
            return Result<AppointmentResponseDTO>.Fail("Already cancelled");
        }

        if (entity.Status == Status.Completed)
        {
            _logger.LogWarning("Appointment {AppointmentId} is completed, cannot cancel", id);
            return Result<AppointmentResponseDTO>.Fail("Completed cannot be cancelled");
        }

        if (entity.Status == Status.Deleted)
        {
            _logger.LogWarning("Appointment {AppointmentId} already deleted", id);
            return Result<AppointmentResponseDTO>.Fail("Already deleted");
        }

        await _uow.Appointments.VirtualDelete(entity);
        await _uow.SaveAsync();
        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        _appointmentsCancelled.Add(1,
            new TagList
            {
                { "worker.id",  entity.WorkerId  },
                { "service.id", entity.ServiceId }
            });

        _logger.LogInformation("Appointment {AppointmentId} cancelled successfully", id);

        // Best-effort: a slot just freed up — tell anyone waiting for this
        // worker on this day. Never let a notification hiccup fail the
        // cancellation itself.
        await NotifyWaitlistSafelyAsync(entity.WorkerId, entity.ScheduledFor);

        return Result<AppointmentResponseDTO>.Ok(null);
    }

    // Wraps IWaitlistService so a notification failure (e.g. a transient SMTP
    // error) never surfaces as a failed cancellation — the appointment is
    // already committed by the time this runs.
    private async Task NotifyWaitlistSafelyAsync(int workerId, DateTime scheduledFor)
    {
        try
        {
            await _waitlist.NotifyWaitlistForAsync(workerId, scheduledFor);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Waitlist notification failed for WorkerId {WorkerId} on {Date}", workerId, scheduledFor);
        }
    }

    // =========================
    // FILTERS
    // =========================
    public async Task<List<AppointmentResponseDTO>> GetByDateRange(DateTime start, DateTime end)
    {
        using var span = _activitySource.StartActivity("GetAppointmentsByDateRange");
        span?.SetTag("filter.start", start.ToString("o"));
        span?.SetTag("filter.end", end.ToString("o"));

        _logger.LogInformation(
            "Fetching appointments between {Start} and {End}", start, end);

        var data = await _uow.Appointments.GetAllAsync(
            a => a.ScheduledFor >= start && a.ScheduledFor <= end,
            q => q.OrderByDescending(a => a.ScheduledFor),
            a => a.Customer, a => a.Worker, a => a.Service);

        span?.SetTag("appointments.count", data.Count);

        return _mapper.Map<List<AppointmentResponseDTO>>(data);
    }

    public async Task<List<AppointmentResponseDTO>> GetByWorker(int workerId)
    {
        using var span = _activitySource.StartActivity("GetAppointmentsByWorker");
        span?.SetTag("filter.workerId", workerId);

        _logger.LogInformation("Fetching appointments for WorkerId {WorkerId}", workerId);

        var data = await _uow.Appointments.GetAllAsync(
            a => a.WorkerId == workerId,
            q => q.OrderByDescending(a => a.ScheduledFor),
            a => a.Customer, a => a.Worker, a => a.Service);

        span?.SetTag("appointments.count", data.Count);

        return _mapper.Map<List<AppointmentResponseDTO>>(data);
    }

    public async Task<List<AppointmentResponseDTO>> GetByCustomer(int customerId)
    {
        using var span = _activitySource.StartActivity("GetAppointmentsByCustomer");
        span?.SetTag("filter.customerId", customerId);

        _logger.LogInformation("Fetching appointments for CustomerId {CustomerId}", customerId);

        var data = await _uow.Appointments.GetAllAsync(
            a => a.CustomerId == customerId,
            q => q.OrderByDescending(a => a.ScheduledFor),
            a => a.Customer, a => a.Worker, a => a.Service);

        span?.SetTag("appointments.count", data.Count);

        return _mapper.Map<List<AppointmentResponseDTO>>(data);
    }

    public async Task<List<AppointmentResponseDTO>> GetByService(int serviceId)
    {
        using var span = _activitySource.StartActivity("GetAppointmentsByService");
        span?.SetTag("filter.serviceId", serviceId);

        _logger.LogInformation("Fetching appointments for ServiceId {ServiceId}", serviceId);

        var data = await _uow.Appointments.GetAllAsync(
            a => a.ServiceId == serviceId,
            q => q.OrderByDescending(a => a.ScheduledFor),
            a => a.Customer, a => a.Worker, a => a.Service);

        span?.SetTag("appointments.count", data.Count);

        return _mapper.Map<List<AppointmentResponseDTO>>(data);
    }

    public async Task<List<AppointmentResponseDTO>> GetByStatus(Status status)
    {
        using var span = _activitySource.StartActivity("GetAppointmentsByStatus");
        span?.SetTag("filter.status", status.ToString());

        _logger.LogInformation("Fetching appointments with status {Status}", status);

        var data = await _uow.Appointments.GetAllAsync(
            a => a.Status == status,
            q => q.OrderByDescending(a => a.ScheduledFor),
            a => a.Customer, a => a.Worker, a => a.Service);

        span?.SetTag("appointments.count", data.Count);

        return _mapper.Map<List<AppointmentResponseDTO>>(data);
    }

    // =========================
    // DELAY APPOINTMENTS
    // =========================
    public async Task<Result<List<AppointmentResponseDTO>>> DelayAppointments(
        List<int> idList, TimeSpan time)
    {
        using var span = _activitySource.StartActivity("DelayAppointments");
        span?.SetTag("appointments.count", idList?.Count ?? 0);
        span?.SetTag("delay.minutes", time.TotalMinutes);

        _logger.LogInformation(
            "Delaying {Count} appointments by {Minutes} minutes",
            idList?.Count ?? 0, time.TotalMinutes);

        if (idList == null || idList.Count == 0)
            return Result<List<AppointmentResponseDTO>>.Fail("No appointments provided");

        if (time <= TimeSpan.Zero)
            return Result<List<AppointmentResponseDTO>>.Fail("Delay time must be greater than zero");

        // A booking listed twice is still delayed once. It used to be moved
        // twice, to a time the check below would never have looked at.
        var ids = idList.Distinct().ToList();

        // Read once before locking, only to learn whose calendars the batch
        // is on. Everything that decides the outcome is read again under the
        // locks.
        var workerIds = new HashSet<int>();
        foreach (var id in ids)
        {
            if (await _uow.Appointments.GetByIdAsync(id) is { } found)
                workerIds.Add(found.WorkerId);
        }

        if (workerIds.Count == 0)
        {
            _logger.LogWarning("None of the {Count} appointments to delay were found", ids.Count);
            return Result<List<AppointmentResponseDTO>>.Ok([]);
        }

        // A delay puts bookings on times nobody has checked, the same
        // check-then-write as a reschedule, so it takes the lock of every
        // worker it moves bookings for (see Create). It used to take none and
        // check nothing: the booking key only refuses two bookings at the same
        // start time, so a 30-minute booking pushed from 15:00 to 15:30 onto a
        // client at 15:45 was saved. RunLockedAsync takes the keys in one
        // fixed order, so two batches over the same workers cannot deadlock.
        var outcome = await _uow.RunLockedAsync(
            workerIds.Select(WorkerCalendarLock).ToList(),
            async () =>
            {
                var batch = new List<Appointment>();
                foreach (var id in ids)
                {
                    var entity = await _uow.Appointments.GetByIdAsync(id);

                    if (entity == null)
                    {
                        _logger.LogWarning("Appointment {AppointmentId} not found for delay", id);
                        continue;
                    }

                    // Handed to another worker between the read above and the
                    // lock, so it is on a calendar this request does not hold.
                    // A conflict, as in Update: the global handler's 409 says
                    // to refresh and try again.
                    if (!workerIds.Contains(entity.WorkerId))
                        throw new ConcurrencyConflictException(
                            $"Appointment {id} moved to worker {entity.WorkerId} while this delay waited for its locks.");

                    batch.Add(entity);
                }

                // Every move is checked before any is made. The whole batch
                // moves or none of it does — a half-delayed day is worse than
                // one that was not delayed — and a refusal must leave nothing
                // staged, since whatever is staged when this returns is saved.
                //
                // The batch moves as one, so its bookings are not checked
                // against each other: 14:00 and 14:30 delayed by half an hour
                // land at 14:30 and 15:00, and the first taking the time the
                // second is leaving is the point, not a clash. Only bookings
                // that stay where they are can be run into. Bookings that are
                // not active are moved as they always were, unchecked: they
                // hold no slot, so they cannot take one from anybody.
                var batchIds = batch.Select(a => a.Id).ToHashSet();
                var calendars = new Dictionary<int, List<Appointment>>();
                foreach (var entity in batch.Where(a => IsActive(a.Status)))
                {
                    var service = await _uow.Services.GetByIdAsync(entity.ServiceId);
                    if (service == null)
                        continue; // As in HasConflictAsync.

                    // One read per worker, not per booking: the calendar is
                    // the worker's whole history, and every other booking
                    // for that worker waits while this request reads it.
                    if (!calendars.TryGetValue(entity.WorkerId, out var calendar))
                        calendars[entity.WorkerId] = calendar =
                            await _uow.Appointments.GetByWorker(entity.WorkerId) ?? [];

                    var newStart = entity.ScheduledFor.Add(time);
                    if (FirstOverlap(calendar, newStart, service.Duration, batchIds) is { } collision)
                    {
                        _logger.LogWarning(
                            "Delay rejected — appointment {AppointmentId} moved to {ScheduledFor} would overlap appointment {OtherAppointmentId} at {OtherScheduledFor}",
                            entity.Id, newStart, collision.Id, collision.ScheduledFor);
                        return Result<List<Appointment>>.Fail(string.Create(
                            CultureInfo.InvariantCulture,
                            $"Appointment {entity.Id} would move to {newStart:yyyy-MM-dd HH:mm} and overlap appointment {collision.Id} at {collision.ScheduledFor:yyyy-MM-dd HH:mm}, so nothing was delayed."));
                    }
                }

                foreach (var entity in batch)
                {
                    entity.ScheduledFor = entity.ScheduledFor.Add(time);
                    entity.LastUpdatedAt = DateTime.UtcNow;
                    _uow.Appointments.Update(entity);
                }

                return Result<List<Appointment>>.Ok(batch);
            });

        if (!outcome.Success)
            return Result<List<AppointmentResponseDTO>>.Fail(outcome.Error!);

        var results = _mapper.Map<List<AppointmentResponseDTO>>(outcome.Data);

        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        _appointmentsDelayed.Add(results.Count,
            new TagList { { "delay.minutes", time.TotalMinutes } });

        _logger.LogInformation(
            "{Delayed} of {Total} appointments delayed by {Minutes} minutes",
            results.Count, idList.Count, time.TotalMinutes);

        return Result<List<AppointmentResponseDTO>>.Ok(results);
    }

    // =========================
    // CANCEL APPOINTMENTS (BATCH)
    // =========================
    public async Task<Result<List<AppointmentResponseDTO>>> CancelAppointments(List<int> idList)
    {
        using var span = _activitySource.StartActivity("CancelAppointments");
        span?.SetTag("appointments.count", idList?.Count ?? 0);

        _logger.LogInformation("Batch cancelling {Count} appointments", idList?.Count ?? 0);

        if (idList == null || idList.Count == 0)
            return Result<List<AppointmentResponseDTO>>.Fail("No appointments provided");

        var results = new List<AppointmentResponseDTO?>();
        var freedSlots = new List<(int WorkerId, DateTime ScheduledFor)>();
        foreach (var id in idList)
        {
            var entity = await _uow.Appointments.GetByIdAsync(id);

            if (entity == null)
            {
                _logger.LogWarning(
                    "Appointment {AppointmentId} not found for batch cancel", id);
                continue;
            }

            // Only a booking still on the calendar can be cancelled, as with
            // the single cancel (Delete). Completed, Cancelled and Deleted
            // ones have already ended. Deleted used to be let through: the
            // booking became Cancelled, CompletedAt was restamped with now,
            // so it lost when it was really called off, it was counted and
            // returned as cancelled again, and the waitlist was told about a
            // slot that had been free all along.
            if (!IsActive(entity.Status))
            {
                _logger.LogWarning(
                    "Appointment {AppointmentId} skipped in batch cancel — status is {Status}",
                    id, entity.Status);
                continue;
            }

            entity.Status = Status.Cancelled;
            entity.CompletedAt = DateTime.UtcNow;
            _uow.Appointments.Update(entity);
            results.Add(_mapper.Map<AppointmentResponseDTO>(entity));
            freedSlots.Add((entity.WorkerId, entity.ScheduledFor));
        }

        await _uow.SaveAsync();
        await InvalidateAndNotifyAsync("appointments", "AppointmentsChanged");

        _appointmentsCancelled.Add(results.Count,
            new TagList { { "source", "batch" } });

        _logger.LogInformation(
            "{Cancelled} of {Total} appointments cancelled",
            results.Count, idList.Count);

        // One worker+day pair notified once even if several appointments for
        // it were cancelled in the same batch.
        foreach (var (workerId, scheduledFor) in freedSlots.Distinct())
            await NotifyWaitlistSafelyAsync(workerId, scheduledFor);

        return Result<List<AppointmentResponseDTO>>.Ok(results!);
    }
}