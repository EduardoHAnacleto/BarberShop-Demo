using System.Linq.Expressions;
using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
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
//   * unique indexes declared in the EF model, honouring their filter
//     (HasFilter) so a filtered index binds only the rows it selects,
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

            // A row the filter leaves out is not in the index at all: a
            // cancelled booking does not hold its slot.
            var filter = IndexFilter(index);
            if (!Satisfies(entry, filter))
                continue;

            var clash = false;

            foreach (var storeKey in QueryKeysMatching(context, entry.Metadata, index.Properties, values, filter))
            {
                if (KeyEquals(storeKey, ownKey))
                    continue;
                // A tracked copy may already be on its way out of the index —
                // deleted, moved, or changed to a status the filter excludes.
                var tracked = FindTracked(context, entry.Metadata, storeKey);
                if (tracked is null
                    || (tracked.State != EntityState.Deleted
                        && KeyEquals(CurrentValues(tracked, index.Properties), values)
                        && Satisfies(tracked, filter)))
                {
                    clash = true;
                    break;
                }
            }

            clash = clash || context.ChangeTracker.Entries()
                .Where(e => e.Metadata == entry.Metadata
                            && e.Entity != entry.Entity
                            && e.State is EntityState.Added or EntityState.Modified)
                .Any(e => KeyEquals(CurrentValues(e, index.Properties), values) && Satisfies(e, filter));

            if (clash)
            {
                throw new DbUpdateException(
                    $"Cannot insert duplicate key in unique index " +
                    $"'{index.GetDatabaseName() ?? index.Name}' on " +
                    $"'{entry.Metadata.DisplayName()}' " +
                    $"({string.Join(", ", index.Properties.Select(p => p.Name))}) " +
                    $"[InMemory emulation of database/schema.sql].");
            }
        }
    }

    // ── Filtered indexes ───────────────────────────────────────────────────
    //
    // HasFilter is raw SQL for SQL Server. The shapes the model uses are
    // understood — "[Column] IN (0, 1)" and "[Column] IS NOT NULL", joined by
    // AND — and anything else throws, so a new filter can never be silently
    // ignored: seeding the demo saves every table, so it fails at startup.

    private sealed record FilterCondition(IProperty Property, object?[]? AllowedValues);

    private static readonly Regex InClause = new(
        @"^\[(?<column>[^\]]+)\]\s+IN\s*\((?<values>[^)]*)\)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NotNullClause = new(
        @"^\[(?<column>[^\]]+)\]\s+IS\s+NOT\s+NULL$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex QuotedString = new(
        @"^N?'(?<text>(?:[^']|'')*)'$",
        RegexOptions.CultureInvariant);

    private static IReadOnlyList<FilterCondition> IndexFilter(IIndex index)
    {
        var filter = index.GetFilter();
        if (string.IsNullOrWhiteSpace(filter))
            return [];

        var conditions = new List<FilterCondition>();
        foreach (var raw in Regex.Split(filter.Trim(), @"\s+AND\s+", RegexOptions.IgnoreCase))
        {
            var clause = raw.Trim();
            while (clause.StartsWith('(') && clause.EndsWith(')'))
                clause = clause[1..^1].Trim();

            if (InClause.Match(clause) is { Success: true } inList)
            {
                var property = FilterColumn(index, inList.Groups["column"].Value, filter);
                var allowed = inList.Groups["values"].Value
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(literal => FilterLiteral(property, literal, filter))
                    .ToArray();
                conditions.Add(new FilterCondition(property, allowed));
            }
            else if (NotNullClause.Match(clause) is { Success: true } notNull)
            {
                conditions.Add(new FilterCondition(
                    FilterColumn(index, notNull.Groups["column"].Value, filter), null));
            }
            else
            {
                throw UnsupportedFilter(index, filter);
            }
        }

        return conditions;
    }

    private static IProperty FilterColumn(IIndex index, string column, string filter)
        => index.DeclaringEntityType.GetProperties().FirstOrDefault(p =>
               string.Equals(p.GetColumnName(), column, StringComparison.OrdinalIgnoreCase)
               || string.Equals(p.Name, column, StringComparison.OrdinalIgnoreCase))
           ?? throw UnsupportedFilter(index, filter);

    // The SQL literal as the property's CLR value: integers (also for enums,
    // which are stored as their number) and quoted strings.
    private static object? FilterLiteral(IProperty property, string literal, string filter)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;

        if (literal.Equals("NULL", StringComparison.OrdinalIgnoreCase))
            return null;

        if (type == typeof(string) && QuotedString.Match(literal) is { Success: true } quoted)
            return quoted.Groups["text"].Value.Replace("''", "'");

        if (long.TryParse(literal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            if (type.IsEnum)
                return Enum.ToObject(type, number);
            if (type == typeof(bool))
                return number != 0;
            if (type.IsPrimitive || type == typeof(decimal))
                return Convert.ChangeType(number, type, CultureInfo.InvariantCulture);
        }

        throw new NotSupportedException(
            $"Cannot read the literal {literal} in the index filter \"{filter}\" " +
            $"as a value of {property.DeclaringType.DisplayName()}.{property.Name} " +
            $"[InMemory emulation of database/schema.sql].");
    }

    private static NotSupportedException UnsupportedFilter(IIndex index, string filter)
        => new(
            $"The filter \"{filter}\" of index '{index.GetDatabaseName() ?? index.Name}' on " +
            $"'{index.DeclaringEntityType.DisplayName()}' is not understood by the InMemory " +
            $"emulation. Teach InMemoryIntegrityInterceptor.IndexFilter its shape.");

    private static bool Satisfies(EntityEntry entry, IReadOnlyList<FilterCondition> filter)
        => filter.All(condition =>
        {
            var value = entry.Property(condition.Property.Name).CurrentValue;
            return condition.AllowedValues is null
                ? value is not null
                : condition.AllowedValues.Any(allowed => Equals(allowed, value));
        });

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
        IReadOnlyList<IProperty> properties, object?[] values,
        IReadOnlyList<FilterCondition>? filter = null)
        => (List<object?[]>)QueryKeysMethod
            .MakeGenericMethod(entityType.ClrType)
            .Invoke(null, [context, entityType, properties, values, filter ?? []])!;

    private static bool PrincipalExistsInStore(DbContext context, IForeignKey fk, object?[] values)
        => QueryKeysMatching(context, fk.PrincipalEntityType, fk.PrincipalKey.Properties, values).Count > 0;

    private static List<object> LoadDependents(DbContext context, IForeignKey fk, object?[] principalKey)
        => (List<object>)LoadEntitiesMethod
            .MakeGenericMethod(fk.DeclaringEntityType.ClrType)
            .Invoke(null, [context, fk.DeclaringEntityType, fk.Properties, principalKey])!;

    private static List<object?[]> QueryKeysCore<TEntity>(
        DbContext context, IEntityType entityType,
        IReadOnlyList<IProperty> properties, object?[] values,
        IReadOnlyList<FilterCondition> filter) where TEntity : class
    {
        var primaryKey = entityType.FindPrimaryKey()!.Properties;

        // Rows come back untracked, so read their key through EF's own
        // accessors — they also understand the Dictionary-backed join entity
        // of the Worker ↔ Service many-to-many.
        return Set<TEntity>(context, entityType)
            .AsNoTracking()
            .Where(Matching<TEntity>(properties, values, filter))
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
        IReadOnlyList<IProperty> properties, object?[] values,
        IReadOnlyList<FilterCondition>? filter = null)
    {
        var parameter = Expression.Parameter(typeof(TEntity), "e");
        Expression? body = null;

        for (var i = 0; i < properties.Count; i++)
        {
            var equal = Expression.Equal(
                Access(parameter, properties[i]),
                Expression.Constant(values[i], properties[i].ClrType));
            body = body is null ? equal : Expression.AndAlso(body, equal);
        }

        foreach (var condition in filter ?? [])
        {
            var access = Access(parameter, condition.Property);
            var type = condition.Property.ClrType;
            var test = condition.AllowedValues is null
                ? Expression.NotEqual(access, Expression.Constant(null, type))
                : condition.AllowedValues
                    .Select(allowed => (Expression)Expression.Equal(access, Expression.Constant(allowed, type)))
                    .DefaultIfEmpty(Expression.Constant(false))
                    .Aggregate(Expression.OrElse);
            body = body is null ? test : Expression.AndAlso(body, test);
        }

        return Expression.Lambda<Func<TEntity, bool>>(body!, parameter);
    }

    private static MethodCallExpression Access(ParameterExpression entity, IProperty property)
        => Expression.Call(
            typeof(EF), nameof(EF.Property), [property.ClrType],
            entity, Expression.Constant(property.Name));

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
