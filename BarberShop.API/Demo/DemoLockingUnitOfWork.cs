using System.Collections.Concurrent;
using BarberShop.Application.Common;
using BarberShop.Application.Interfaces;
using BarberShop.Infrastructure.UnitOfWork;

namespace BarberShop.API.Demo;

// AppointmentsService checks that a slot is free and books it inside
// IUnitOfWork.RunLockedAsync, which on SQL Server holds an sp_getapplock per
// worker calendar, so two bookings for one barber are checked one after the
// other. On the InMemory provider UnitOfWork skips the lock ("a single
// developer, no race to close"). The public demo is not a single developer:
// two visitors can book the same barber at the same moment, and both checks
// would pass before either write.
//
// The demo runs as one process, so an in-process lock per key gives the same
// guarantee sp_getapplock gives across connections. This wrapper takes those
// locks, then lets UnitOfWork run the operation exactly as it does on
// InMemory. The filtered unique index on (worker, start time) stays the
// backstop, as in production: InMemoryIntegrityInterceptor enforces it.
public sealed class DemoLockingUnitOfWork(UnitOfWork inner, DemoCalendarLocks locks) : IUnitOfWork
{
    public IAppointmentRepository Appointments => inner.Appointments;
    public ICustomerRepository Customers => inner.Customers;
    public IServiceRepository Services => inner.Services;
    public IWorkerRepository Workers => inner.Workers;
    public IUserRepository Users => inner.Users;
    public IWorkingHoursRepository WorkingHours => inner.WorkingHours;
    public IBusinessScheduleRepository BusinessSchedules => inner.BusinessSchedules;
    public IReviewRepository Reviews => inner.Reviews;
    public IWaitlistRepository Waitlist => inner.Waitlist;
    public IWorkerScheduleRepository WorkerSchedules => inner.WorkerSchedules;

    public Task<int> SaveAsync() => inner.SaveAsync();

    public async Task<T> RunLockedAsync<T>(
        IReadOnlyCollection<string> lockKeys,
        Func<Task<T>> operation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lockKeys);
        await using var held = await locks.AcquireAsync(lockKeys, ct);
        return await inner.RunLockedAsync(lockKeys, operation, ct);
    }

    // The container owns the UnitOfWork it injected and disposes it itself.
    public void Dispose() { }
}

/// <summary>
/// One exclusive lock per key, shared by every request in the process — the
/// in-process counterpart of sp_getapplock's named locks.
/// </summary>
public sealed class DemoCalendarLocks(TimeSpan? timeout = null)
{
    // Same wait as UnitOfWork's sp_getapplock: a booking holds its worker's
    // lock for a few short queries, so reaching this means something is stuck,
    // and a 409 the client can retry beats a request that hangs.
    private readonly TimeSpan _timeout = timeout ?? TimeSpan.FromSeconds(10);

    // One entry per worker calendar ever locked: bounded by the number of
    // barbers, so it is never pruned.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public async Task<IAsyncDisposable> AcquireAsync(IReadOnlyCollection<string> keys, CancellationToken ct)
    {
        // Ordinal order, as UnitOfWork takes its locks: two requests each
        // holding one key of a pair and waiting for the other would deadlock.
        var ordered = keys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var taken = new List<SemaphoreSlim>(ordered.Length);
        try
        {
            foreach (var key in ordered)
            {
                var semaphore = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
                if (!await semaphore.WaitAsync(_timeout, ct))
                {
                    throw new ConcurrencyConflictException(
                        $"Could not take the lock '{key}' within {_timeout.TotalSeconds:0.#} seconds.")
                    {
                        LockNotAcquired = true,
                    };
                }
                taken.Add(semaphore);
            }
        }
        catch
        {
            Release(taken);
            throw;
        }

        return new Held(taken);
    }

    private static void Release(List<SemaphoreSlim> taken)
    {
        for (var i = taken.Count - 1; i >= 0; i--)
            taken[i].Release();
        taken.Clear();
    }

    private sealed class Held(List<SemaphoreSlim> taken) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            Release(taken);
            return ValueTask.CompletedTask;
        }
    }
}
