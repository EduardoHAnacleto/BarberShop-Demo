using BarberShop.Application.Common;
using BarberShop.Application.Interfaces;
using BarberShop.Infrastructure.Data;
using BarberShop.Infrastructure.Repositories;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Data;

namespace BarberShop.Infrastructure.UnitOfWork;

public class UnitOfWork : IUnitOfWork
{
    /// <summary>
    /// How long RunLockedAsync waits for another request to release a lock.
    /// A booking holds its worker's lock for a handful of short queries, so
    /// ten seconds is a long queue; reaching it means something is stuck, and
    /// a 409 the client can retry is better than a request that hangs until
    /// the HTTP timeout.
    /// </summary>
    private const int LockTimeoutMs = 10_000;

    private readonly AppDbContext _context;

    public IAppointmentRepository Appointments { get; }
    public ICustomerRepository Customers { get; }
    public IServiceRepository Services { get; }
    public IWorkerRepository Workers { get; }
    public IUserRepository Users { get; }
    public IWorkingHoursRepository WorkingHours { get; }
    public IBusinessScheduleRepository BusinessSchedules { get; }
    public IReviewRepository Reviews { get; }
    public IWaitlistRepository Waitlist { get; }
    public IWorkerScheduleRepository WorkerSchedules { get; }

    public UnitOfWork(AppDbContext context)
    {
        _context = context;
        Appointments = new AppointmentRepository(context);
        Customers = new CustomerRepository(context);
        Services = new ServiceRepository(context);
        Workers = new WorkerRepository(context);
        Users = new UserRepository(context);
        WorkingHours = new WorkingHoursRepository(context);
        BusinessSchedules = new BusinessScheduleRepository(context);
        Reviews = new ReviewRepository(context);
        Waitlist = new WaitlistRepository(context);
        WorkerSchedules = new WorkerScheduleRepository(context);
    }

    public async Task<int> SaveAsync()
    {
        try
        {
            return await _context.SaveChangesAsync();
        }
        catch (Exception ex) when (IsConcurrencyConflict(ex))
        {
            // Translated here, where the provider's error numbers are in
            // scope. The application layer only needs to know that it lost a
            // race, not which engine said so.
            throw new ConcurrencyConflictException(
                "The database aborted this operation to resolve a concurrent conflict.", ex);
        }
    }

    public async Task<T> RunLockedAsync<T>(
        IReadOnlyCollection<string> lockKeys,
        Func<Task<T>> operation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lockKeys);
        ArgumentNullException.ThrowIfNull(operation);
        if (lockKeys.Count == 0 || lockKeys.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("At least one non-empty lock key is required.", nameof(lockKeys));

        // Ordinal, so every caller takes a given set of keys in the same
        // sequence. Two requests each holding one key of a pair and waiting
        // for the other would otherwise deadlock.
        var keys = lockKeys
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // Development runs on the in-memory provider, which has no
        // transactions (beginning one throws) and no sp_getapplock. It also
        // serves a single developer, so there is no race to close. Checked
        // by name rather than "is not SQL Server" so that any other relational
        // provider fails loudly on the EXEC below instead of silently running
        // without its lock.
        if (_context.Database.IsInMemory())
        {
            _context.ChangeTracker.Clear();
            var unlocked = await operation();
            await SaveAsync();
            return unlocked;
        }

        // The transaction has to be opened inside the execution strategy:
        // EnableRetryOnFailure refuses one opened outside it. The strategy
        // may then run this delegate more than once, which is why the
        // tracker is cleared first and the operation does all its own
        // reading (see IUnitOfWork.RunLockedAsync).
        var strategy = _context.Database.CreateExecutionStrategy();
        try
        {
            return await strategy.ExecuteAsync(async cancellationToken =>
            {
                _context.ChangeTracker.Clear();

                await using var transaction =
                    await _context.Database.BeginTransactionAsync(cancellationToken);

                foreach (var key in keys)
                    await AcquireAppLockAsync(key, cancellationToken);

                var result = await operation();

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return result;
            }, ct);
        }
        catch (Exception ex) when (IsConcurrencyConflict(ex))
        {
            // Outside the strategy, not inside, so that a deadlock (1205) is
            // still a transient error the strategy retries with a fresh
            // attempt; only what survives the retries is translated.
            throw new ConcurrencyConflictException(
                "The database aborted this operation to resolve a concurrent conflict.", ex);
        }
    }

    /// <summary>
    /// Takes an exclusive application lock named <paramref name="key"/>,
    /// owned by the current transaction. The name is a parameter, never
    /// spliced into the SQL.
    /// </summary>
    private async Task AcquireAppLockAsync(string key, CancellationToken ct)
    {
        var resource = new SqlParameter("@resource", SqlDbType.NVarChar, 255) { Value = key };
        var timeout = new SqlParameter("@timeout", SqlDbType.Int) { Value = LockTimeoutMs };
        var returnCode = new SqlParameter("@returnCode", SqlDbType.Int) { Direction = ParameterDirection.Output };

        await _context.Database.ExecuteSqlRawAsync(
            "EXEC @returnCode = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[] { resource, timeout, returnCode },
            ct);

        EnsureLockGranted(returnCode.Value is int code ? code : -999, key);
    }

    /// <summary>
    /// sp_getapplock reports failure in its return value, not as an error:
    /// 0 granted at once, 1 granted after waiting; -1 timed out, -2 cancelled,
    /// -3 chosen as a deadlock victim, -999 a bad call. Ignoring it would run
    /// the operation unprotected, which is the race the lock exists to close.
    /// </summary>
    internal static void EnsureLockGranted(int returnCode, string key)
    {
        if (returnCode >= 0)
            return;

        throw new ConcurrencyConflictException(
            $"Could not take the lock '{key}' (sp_getapplock returned {returnCode}).")
        {
            LockNotAcquired = true,
        };
    }

    /// <summary>
    /// SQL Server reports a broken lock cycle rather than a data problem:
    /// 1205 is the deadlock victim, 3960 and 41302 are snapshot and
    /// serializable update conflicts.
    /// </summary>
    private static bool IsConcurrencyConflict(Exception ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            // 2601/2627 unique index or constraint violation — the booking
            // key rejecting a duplicate slot. 1205 deadlock victim,
            // 3960/41302 snapshot and serializable update conflicts.
            if (e is Microsoft.Data.SqlClient.SqlException sql &&
                sql.Number is 2601 or 2627 or 1205 or 3960 or 41302)
                return true;
        }
        return false;
    }

    public void Dispose() => _context.Dispose();
}
