namespace BarberShop.Application.Interfaces;

public interface IUnitOfWork : IDisposable
{
    IAppointmentRepository Appointments { get; }
    ICustomerRepository Customers { get; }
    IServiceRepository Services { get; }
    IWorkerRepository Workers { get; }
    IUserRepository Users { get; }
    IWorkingHoursRepository WorkingHours { get; }
    IBusinessScheduleRepository BusinessSchedules { get; }
    IReviewRepository Reviews { get; }
    IWaitlistRepository Waitlist { get; }
    IWorkerScheduleRepository WorkerSchedules { get; }

    /// <summary>
    /// Saves every pending change in one SaveChangesAsync, which EF Core runs
    /// as its own retryable transaction: all of it lands, or none of it.
    ///
    /// There is deliberately no way to open a transaction across several
    /// saves. The context is configured with EnableRetryOnFailure, and that
    /// execution strategy refuses user-initiated transactions outright:
    /// BeginTransaction/Commit as separate calls threw
    /// InvalidOperationException on the first line, every time. Those methods
    /// used to sit on this interface and a caller reached for them, which is
    /// how first-time Google sign-in came to be permanently broken. Writes
    /// that must land together are staged on the context (linked by
    /// navigation properties, not pre-fetched ids) and saved once. The one
    /// transaction this interface does open is RunLockedAsync's, and only
    /// because a lock needs one to live in.
    /// </summary>
    Task<int> SaveAsync();

    /// <summary>
    /// Runs <paramref name="operation"/> while holding exclusive locks on
    /// <paramref name="lockKeys"/>, then saves what it staged and commits.
    /// Any other request asking for one of the same keys waits until this one
    /// has committed or rolled back.
    ///
    /// For check-then-write sequences a database key cannot guard. The booking
    /// path reads a worker's calendar for overlaps and then inserts; two
    /// requests doing that at once both read "free" and both insert, and no
    /// unique index can say "these two intervals overlap". With both requests
    /// locking the same worker, the second one reads the calendar only after
    /// the first one's booking is committed, and sees it.
    ///
    /// On SQL Server this is sp_getapplock, owned by a transaction opened
    /// inside the execution strategy, so the lock is released by the commit
    /// (or the rollback) and never outlives the request. The in-memory
    /// provider used in Development has neither, and runs the operation
    /// without a lock.
    ///
    /// Contract for <paramref name="operation"/>, because a transient fault
    /// makes the execution strategy run it again from the start:
    /// <list type="bullet">
    /// <item>Do every read, mapping and Add/Update inside it. The change
    /// tracker is cleared at the start of each attempt, so that rows added
    /// by an attempt that failed are not inserted twice by the next one.
    /// Anything loaded or staged before the call is detached and will not
    /// be saved; an entity loaded outside and attached to a new one inside
    /// would be inserted as new.</item>
    /// <item>Do not call SaveAsync; this method saves once, after the
    /// operation returns.</item>
    /// <item>Return what the caller needs afterwards. Database-generated ids
    /// are only set once this method returns, so map responses then, not
    /// inside.</item>
    /// <item>To refuse, return before staging anything. Whatever is staged
    /// when it returns is saved, whatever it returns; throwing rolls back
    /// instead, and the exception reaches the caller.</item>
    /// </list>
    ///
    /// Keys are taken in one fixed (ordinal) order whatever order they are
    /// passed in, so two callers that need the same pair cannot each hold
    /// one and wait for the other.
    /// </summary>
    /// <exception cref="Common.ConcurrencyConflictException">
    /// A lock could not be taken in time (LockNotAcquired is true), or the
    /// save was refused for a concurrent write, as with SaveAsync.
    /// </exception>
    Task<T> RunLockedAsync<T>(
        IReadOnlyCollection<string> lockKeys,
        Func<Task<T>> operation,
        CancellationToken ct = default);
}
