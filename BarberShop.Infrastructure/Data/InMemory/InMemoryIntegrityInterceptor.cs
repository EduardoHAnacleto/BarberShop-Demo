using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace BarberShop.Infrastructure.Data.InMemory;

// The EF Core InMemory provider stores rows but enforces none of the
// relational rules SQL Server applies: no foreign keys, no unique indexes and
// no ON DELETE CASCADE for rows that are not tracked. Several services rely on
// those rules — e.g. WorkersService/ServicesService/CustomersService.Delete
// turn the DB's FK violation into "Cannot delete: it has existing
// appointments". Without this interceptor the Portfolio demo would happily
// delete a worker and leave orphaned appointments behind.
//
// Registered only for the Portfolio (InMemory) environment. It re-creates the
// constraints of database/schema.sql — the script that builds the production
// database — before every SaveChanges:
//   * unique indexes declared in the EF model,
//   * FK existence for inserted/updated dependents,
//   * ON DELETE CASCADE for the FKs listed in DatabaseCascadeRules, and
//     NO ACTION (reject the delete) for every other FK.
// Violations throw DbUpdateException, exactly the type SQL Server raises, so
// existing catch blocks behave the same way they do in production.
public sealed class InMemoryIntegrityInterceptor : SaveChangesInterceptor
{
    private readonly IReadOnlySet<(Type Dependent, string ForeignKeyProperty)> _databaseCascades;

    public InMemoryIntegrityInterceptor(
        IEnumerable<(Type Dependent, string ForeignKeyProperty)> databaseCascades)
    {
        _databaseCascades = databaseCascades.ToHashSet();
    }

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData, InterceptionResult<int> result)
    {
        if (eventData.Context is not null)
            Enforce(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null)
            Enforce(eventData.Context);
        return ValueTask.FromResult(result);
    }

    private void Enforce(DbContext context)
    {
        context.ChangeTracker.DetectChanges();

        ApplyDeleteRules(context);

        foreach (var entry in context.ChangeTracker.Entries()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified)
                     .ToList())
        {
            CheckForeignKeysExist(context, entry);
            CheckUniqueIndexes(context, entry);
        }
    }

    // ── Deletes: cascade or reject ─────────────────────────────────────────

    private void ApplyDeleteRules(DbContext context)
    {
        var queue = new Queue<EntityEntry>(
            context.ChangeTracker.Entries().Where(e => e.State == EntityState.Deleted));
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var restricted = new List<(IForeignKey Fk, object?[] PrincipalKey)>();

        while (queue.Count > 0)
        {
            var principal = queue.Dequeue();
            if (!visited.Add(principal.Entity))
                continue;

            foreach (var fk in principal.Metadata.GetReferencingForeignKeys())
            {
                var principalKey = fk.PrincipalKey.Properties
                    .Select(p => principal.Property(p.Name).OriginalValue)
                    .ToArray();

                if (IsDatabaseCascade(fk))
                {
                    foreach (var dependent in LoadDependents(context, fk, principalKey))
                    {
                        var dependentEntry = context.Entry(dependent);
                        if (dependentEntry.State == EntityState.Deleted)
                            continue;
                        dependentEntry.State = EntityState.Deleted;
                        queue.Enqueue(dependentEntry);
                    }
                }
                else
                {
                    restricted.Add((fk, principalKey));
                }
            }
        }

        // Checked after every cascade has been applied — SQL Server evaluates
        // NO ACTION constraints at the end of the statement the same way.
        foreach (var (fk, principalKey) in restricted)
        {
            if (StillReferenced(context, fk, principalKey))
            {
                throw new DbUpdateException(
                    $"The DELETE statement conflicted with the REFERENCE constraint on " +
                    $"'{fk.DeclaringEntityType.DisplayName()}' " +
                    $"({string.Join(", ", fk.Properties.Select(p => p.Name))}) " +
                    $"[InMemory emulation of database/schema.sql].");
            }
        }
    }

    private bool IsDatabaseCascade(IForeignKey fk)
        => fk.Properties.Count == 1
           && _databaseCascades.Contains((fk.DeclaringEntityType.ClrType, fk.Properties[0].Name));

    // True when a row that is not being deleted still points at the principal.
    private static bool StillReferenced(DbContext context, IForeignKey fk, object?[] principalKey)
    {
        foreach (var storeKey in QueryDependentKeys(context, fk, principalKey))
        {
            var tracked = FindTracked(context, fk.DeclaringEntityType, storeKey);
            if (tracked is null)
                return true;
            if (tracked.State == EntityState.Deleted)
                continue;
            if (KeyEquals(CurrentValues(tracked, fk.Properties), principalKey))
                return true;
        }

        // Tracked dependents added or re-pointed in this same unit of work.
        return context.ChangeTracker.Entries()
            .Where(e => e.Metadata == fk.DeclaringEntityType
                        && e.State is EntityState.Added or EntityState.Modified)
            .Any(e => KeyEquals(CurrentValues(e, fk.Properties), principalKey));
    }

    // ── Inserts/updates: FK targets must exist ─────────────────────────────

    private static void CheckForeignKeysExist(DbContext context, EntityEntry entry)
    {
        foreach (var fk in entry.Metadata.GetForeignKeys())
        {
            var values = CurrentValues(entry, fk.Properties);
            if (values.Any(v => v is null))
                continue;

            var tracked = FindTracked(context, fk.PrincipalEntityType, values, fk.PrincipalKey);
            if (tracked is not null)
            {
                if (tracked.State == EntityState.Deleted)
                    throw ForeignKeyViolation(entry, fk);
                continue;
            }

            if (!PrincipalExistsInStore(context, fk, values))
                throw ForeignKeyViolation(entry, fk);
        }
    }

    private static DbUpdateException ForeignKeyViolation(EntityEntry entry, IForeignKey fk)
        => new(
            $"The INSERT/UPDATE statement conflicted with the FOREIGN KEY constraint " +
            $"'{entry.Metadata.DisplayName()}' → '{fk.PrincipalEntityType.DisplayName()}' " +
            $"[InMemory emulation of database/schema.sql].");

    // ── Unique indexes ─────────────────────────────────────────────────────

    private static void CheckUniqueIndexes(DbContext context, EntityEntry entry)
    {
        var primaryKey = entry.Metadata.FindPrimaryKey()!;
        var ownKey = CurrentValues(entry, primaryKey.Properties);

        foreach (var index in entry.Metadata.GetIndexes().Where(i => i.IsUnique))
        {
            var values = CurrentValues(entry, index.Properties);
            // SQL Server's EF convention filters unique indexes on nullable
            // columns with IS NOT NULL, so null values never collide.
            if (values.Any(v => v is null))
                continue;

            var clash = false;

            foreach (var storeKey in QueryKeysMatching(context, entry.Metadata, index.Properties, values))
            {
                if (KeyEquals(storeKey, ownKey))
                    continue;
                var tracked = FindTracked(context, entry.Metadata, storeKey);
                if (tracked is null
                    || (tracked.State != EntityState.Deleted
                        && KeyEquals(CurrentValues(tracked, index.Properties), values)))
                {
                    clash = true;
                    break;
                }
            }

            clash = clash || context.ChangeTracker.Entries()
                .Where(e => e.Metadata == entry.Metadata
                            && e.Entity != entry.Entity
                            && e.State is EntityState.Added or EntityState.Modified)
                .Any(e => KeyEquals(CurrentValues(e, index.Properties), values));

            if (clash)
            {
                throw new DbUpdateException(
                    $"Cannot insert duplicate key in unique index on " +
                    $"'{entry.Metadata.DisplayName()}' " +
                    $"({string.Join(", ", index.Properties.Select(p => p.Name))}) " +
                    $"[InMemory emulation of database/schema.sql].");
            }
        }
    }

    // ── Store queries (generic over the entity CLR type) ───────────────────

    private static readonly MethodInfo QueryKeysMethod = typeof(InMemoryIntegrityInterceptor)
        .GetMethod(nameof(QueryKeysCore), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo LoadEntitiesMethod = typeof(InMemoryIntegrityInterceptor)
        .GetMethod(nameof(LoadEntitiesCore), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static List<object?[]> QueryDependentKeys(
        DbContext context, IForeignKey fk, object?[] principalKey)
        => QueryKeysMatching(context, fk.DeclaringEntityType, fk.Properties, principalKey);

    private static List<object?[]> QueryKeysMatching(
        DbContext context, IEntityType entityType,
        IReadOnlyList<IProperty> properties, object?[] values)
        => (List<object?[]>)QueryKeysMethod
            .MakeGenericMethod(entityType.ClrType)
            .Invoke(null, [context, entityType, properties, values])!;

    private static bool PrincipalExistsInStore(DbContext context, IForeignKey fk, object?[] values)
        => QueryKeysMatching(context, fk.PrincipalEntityType, fk.PrincipalKey.Properties, values).Count > 0;

    private static List<object> LoadDependents(DbContext context, IForeignKey fk, object?[] principalKey)
        => (List<object>)LoadEntitiesMethod
            .MakeGenericMethod(fk.DeclaringEntityType.ClrType)
            .Invoke(null, [context, fk.DeclaringEntityType, fk.Properties, principalKey])!;

    private static List<object?[]> QueryKeysCore<TEntity>(
        DbContext context, IEntityType entityType,
        IReadOnlyList<IProperty> properties, object?[] values) where TEntity : class
    {
        var primaryKey = entityType.FindPrimaryKey()!.Properties;

        // Rows come back untracked, so read their key through EF's own
        // accessors — they also understand the Dictionary-backed join entity
        // of the Worker ↔ Service many-to-many.
        return Set<TEntity>(context, entityType)
            .AsNoTracking()
            .Where(Matching<TEntity>(properties, values))
            .AsEnumerable()
            .Select(e => primaryKey
                .Select(p => p.GetGetter().GetClrValueUsingContainingEntity(e))
                .ToArray())
            .ToList();
    }

    private static List<object> LoadEntitiesCore<TEntity>(
        DbContext context, IEntityType entityType,
        IReadOnlyList<IProperty> properties, object?[] values) where TEntity : class
        => Set<TEntity>(context, entityType)
            .Where(Matching<TEntity>(properties, values))
            .AsEnumerable()
            .Cast<object>()
            .ToList();

    private static IQueryable<TEntity> Set<TEntity>(DbContext context, IEntityType entityType)
        where TEntity : class
        => entityType.HasSharedClrType
            ? context.Set<TEntity>(entityType.Name)
            : context.Set<TEntity>();

    private static Expression<Func<TEntity, bool>> Matching<TEntity>(
        IReadOnlyList<IProperty> properties, object?[] values)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        Expression? body = null;

        for (var i = 0; i < properties.Count; i++)
        {
            var property = properties[i];
            var access = Expression.Call(
                typeof(EF), nameof(EF.Property), [property.ClrType],
                parameter, Expression.Constant(property.Name));
            var equal = Expression.Equal(access, Expression.Constant(values[i], property.ClrType));
            body = body is null ? equal : Expression.AndAlso(body, equal);
        }

        return Expression.Lambda<Func<TEntity, bool>>(body!, parameter);
    }

    // ── Change-tracker helpers ─────────────────────────────────────────────

    private static EntityEntry? FindTracked(DbContext context, IEntityType entityType, object?[] key)
        => FindTracked(context, entityType, key, entityType.FindPrimaryKey()!);

    private static EntityEntry? FindTracked(
        DbContext context, IEntityType entityType, object?[] key, IKey entityKey)
        => context.ChangeTracker.Entries()
            .FirstOrDefault(e => e.Metadata == entityType
                                 && KeyEquals(CurrentValues(e, entityKey.Properties), key));

    private static object?[] CurrentValues(EntityEntry entry, IReadOnlyList<IProperty> properties)
        => properties.Select(p => entry.Property(p.Name).CurrentValue).ToArray();

    private static bool KeyEquals(object?[] left, object?[] right)
        => left.Length == right.Length
           && left.Zip(right).All(pair => Equals(pair.First, pair.Second));
}
