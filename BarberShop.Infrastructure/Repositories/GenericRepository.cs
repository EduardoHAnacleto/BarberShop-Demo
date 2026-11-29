using BarberShop.Application.Common;
using BarberShop.Application.Interfaces;
using BarberShop.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace BarberShop.Infrastructure.Repositories;

public class GenericRepository<T> : IRepository<T> where T : class
{
    protected readonly AppDbContext _context;
    protected readonly DbSet<T> _dbSet;

    public GenericRepository(AppDbContext context)
    {
        _context = context;
        _dbSet = _context.Set<T>();
    }
    public async Task<T> AddAsync(T entity, params Expression<Func<T, object>>[] includes)
    {
        await _dbSet.AddAsync(entity);
        return entity;
    }

    public async Task<List<T>> GetAllAsync(
        Expression<Func<T, bool>>? filter = null,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        params Expression<Func<T, object>>[] includes)
    {
        IQueryable<T> query = _dbSet;

        // Includes
        if (includes != null && includes.Length > 0)
        {
            foreach (var include in includes)
                query = query.Include(include);
        }

        // Filter
        if (filter != null)
            query = query.Where(filter);

        // Order
        if (orderBy != null)
            query = orderBy(query);

        return await query.ToListAsync();
    }

    // ===============================
    // GET PAGED
    // ===============================
    public async Task<PagedResult<T>> GetPagedAsync(
        PaginationParams pagination,
        Expression<Func<T, bool>>? filter = null,
        Func<IQueryable<T>, IOrderedQueryable<T>>? orderBy = null,
        params Expression<Func<T, object>>[] includes)
    {
        IQueryable<T> query = _dbSet;

        if (includes != null && includes.Length > 0)
            foreach (var include in includes)
                query = query.Include(include);

        if (filter != null)
            query = query.Where(filter);

        if (orderBy != null)
            query = orderBy(query);

        var totalCount = await query.CountAsync();

        var items = await query
            .Skip((pagination.Page - 1) * pagination.PageSize)
            .Take(pagination.PageSize)
            .ToListAsync();

        return PagedResult<T>.Create(items, totalCount, pagination);
    }
    public async Task<T?> GetByIdAsync(int id, params Expression<Func<T, object>>[] includes)
    {
        IQueryable<T> query = _dbSet;

        // Includes
        if (includes != null && includes.Length > 0)
        {
            foreach (var include in includes)
                query = query.Include(include);
        }

        var entity = await query.FirstOrDefaultAsync(e => EF.Property<int>(e, "Id") == id);

        return entity;
    }

    /// <summary>
    /// Stages the changes made to <paramref name="entity"/>, which must be an
    /// entity this context loaded. Only the columns whose values changed are
    /// written.
    ///
    /// It used to call DbSet.Update, which marks every column modified, so the
    /// UPDATE rewrote the whole row from this copy. Any writer whose copy was
    /// older than the row then put back what others had changed since it read
    /// it. The reminder sweep loads the Scheduled bookings, spends seconds
    /// sending emails, and only then saves its "reminder sent" mark — and that
    /// save brought back the old time of a booking delayed in the meantime, or
    /// made a booking cancelled in the meantime Scheduled again. A failed
    /// sign-in that saved its attempt count after a password change could
    /// even restore the old password hash and security stamp.
    ///
    /// For a tracked entity there is nothing to do here: SaveChanges compares
    /// it with the values it was loaded with and writes the ones that differ.
    /// A detached entity is refused rather than attached as modified, because
    /// with no loaded values to compare against EF could only write all of it,
    /// which is the stale write above. Load it through this context first.
    /// </summary>
    public void Update(T entity, params Expression<Func<T, object>>[] includes)
    {
        if (_context.Entry(entity).State == EntityState.Detached)
            throw new InvalidOperationException(
                $"Update was given a {typeof(T).Name} this context is not tracking. Saving it would " +
                "write every column from a copy that may be out of date; load it through this " +
                "context and change it there instead.");
    }

    public void Delete(T entity, params Expression<Func<T, object>>[] includes)
    {
        _dbSet.Remove(entity);
    }
}
