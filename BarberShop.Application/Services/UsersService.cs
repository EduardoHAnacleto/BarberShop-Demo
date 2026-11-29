using AutoMapper;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BarberShop.Application.Services;

public class UsersService : BaseService, IUsersService
{
    // =========================
    // OBSERVABILITY
    // =========================
    private static readonly ActivitySource _activitySource =
        new("BarberShop.UsersService");

    private static readonly Meter _meter =
        new("BarberShop.UsersService");

    private static readonly Counter<long> _usersCreated =
        _meter.CreateCounter<long>(
            "barbershop.users.created",
            description: "Total number of users created");

    private static readonly Counter<long> _usersDeleted =
        _meter.CreateCounter<long>(
            "barbershop.users.deleted",
            description: "Total number of users deleted");

    private static readonly Histogram<double> _operationDuration =
        _meter.CreateHistogram<double>(
            "barbershop.users.operation_duration",
            unit: "ms",
            description: "Duration of user operations");

    // =========================
    // DEPENDENCIES
    // =========================
    private readonly IUnitOfWork _uow;
    private readonly IMapper _mapper;
    private readonly ILogger<UsersService> _logger;
    private readonly ISecurityStampService _stamps;

    public UsersService(
        IUnitOfWork uow,
        IMapper mapper,
        IRedisService redis,
        INotificationPublisher notifications,
        ILogger<UsersService> logger,
        ISecurityStampService stamps) : base(redis, notifications, logger)
    {
        _uow = uow;
        _mapper = mapper;
        _logger = logger;
        _stamps = stamps;
    }

    // =========================
    // GET ALL
    // =========================
    public async Task<List<UserResponseDTO>> GetAllAsync()
    {
        using var span = _activitySource.StartActivity("GetAllUsers");

        _logger.LogInformation("Fetching all users");

        var result = await GetCachedAsync(
            "users:all",
            async () => _mapper.Map<List<UserResponseDTO>>(await _uow.Users.GetAllAsync())
        );

        var count = result?.Count ?? 0;
        span?.SetTag("users.count", count);
        _logger.LogInformation("Fetched {Count} users", count);

        return result ?? [];
    }

    // =========================
    // GET ALL PAGED
    // =========================
    public async Task<PagedResult<UserResponseDTO>> GetAllAsync(PaginationParams pagination)
    {
        using var span = _activitySource.StartActivity("GetAllUsersPaged");
        span?.SetTag("pagination.page", pagination.Page);
        span?.SetTag("pagination.pageSize", pagination.PageSize);

        _logger.LogInformation(
            "Fetching users page {Page} (size {PageSize})",
            pagination.Page, pagination.PageSize);

        var paged = await _uow.Users.GetPagedAsync(pagination);

        var mapped = PagedResult<UserResponseDTO>.Create(
            _mapper.Map<List<UserResponseDTO>>(paged.Items),
            paged.TotalCount,
            pagination);

        span?.SetTag("users.totalCount", mapped.TotalCount);

        _logger.LogInformation(
            "Fetched page {Page}/{TotalPages} ({TotalCount} total users)",
            mapped.Page, mapped.TotalPages, mapped.TotalCount);

        return mapped;
    }

    // =========================
    // GET BY ID
    // =========================
    public async Task<UserResponseDTO?> GetByIdAsync(int id)
    {
        using var span = _activitySource.StartActivity("GetUserById");
        span?.SetTag("user.id", id);

        _logger.LogInformation("Fetching user {UserId}", id);

        var result = await GetCachedAsync(
            $"users:{id}",
            async () =>
            {
                var user = await _uow.Users.GetByIdAsync(id);
                return user == null ? null : _mapper.Map<UserResponseDTO>(user);
            }
        );

        if (result == null)
            _logger.LogWarning("User {UserId} not found", id);

        return result;
    }

    // =========================
    // CREATE
    // =========================
    public async Task<Result<UserResponseDTO>> Create(UserRequestDTO dto)
    {
        // An account created without a role is a client, the role with the
        // least access: a body that forgets the field must never come out as
        // staff or an admin. It is what create has always done (an omitted
        // role was the enum's default, Client) and what the admin users form
        // starts from; it always sends the role it shows. Registration does
        // not come through here: AuthService makes its users clients itself.
        var role = dto.UserRole ?? UserRoles.Client;

        using var span = _activitySource.StartActivity("CreateUser");
        span?.SetTag("user.email", dto.Email);
        span?.SetTag("user.role", role.ToString());

        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation(
            "Creating user with email {Email} and role {Role}",
            dto.Email, role);

        if (string.IsNullOrWhiteSpace(dto.Email))
        {
            _logger.LogWarning("User creation failed — invalid email");
            return Result<UserResponseDTO>.Fail("Invalid Email");
        }

        // Create needs a password; update does not. UserRequestValidator only
        // enforces the length of one that was supplied, because the admin
        // users form sends an empty password on an edit to mean "keep the
        // current one" — so the model alone cannot tell the two apart. Without
        // this check an account could be created with an empty hash: nothing
        // would match it and nobody could sign in, or ever say why.
        if (string.IsNullOrWhiteSpace(dto.PasswordHash))
        {
            _logger.LogWarning(
                "User creation failed — no password supplied for {Email}", dto.Email);
            return Result<UserResponseDTO>.Fail("Password is required");
        }

        var exists = await _uow.Users.GetAllAsync(u => u.Email == dto.Email);

        if (exists.Any())
        {
            _logger.LogWarning(
                "User creation failed — email already exists: {Email}", dto.Email);
            return Result<UserResponseDTO>.Fail("Email already exists");
        }

        var user = _mapper.Map<User>(dto);

        // An account created without saying whether it is active is active.
        // That is what create has always done (the DTO used to default to
        // true), what the admin users form asks for (its blank form is
        // active, and it always sends the box), and what a new account is
        // for. One nobody can sign in to is a deliberate choice, made by
        // sending isActive: false.
        user.IsActive = dto.IsActive ?? true;
        user.UserRole = role;

        await _uow.Users.AddAsync(user);
        await _uow.SaveAsync();
        await InvalidateAndNotifyAsync("users", "UsersChanged");

        stopwatch.Stop();

        span?.SetTag("user.id", user.Id);
        _usersCreated.Add(1,
            new TagList { { "role", role.ToString() } });
        _operationDuration.Record(
            stopwatch.Elapsed.TotalMilliseconds,
            new TagList { { "operation", "create" } });

        _logger.LogInformation(
            "User {UserId} ({Email}) created in {ElapsedMs}ms",
            user.Id, user.Email, stopwatch.Elapsed.TotalMilliseconds);

        return Result<UserResponseDTO>.Ok(_mapper.Map<UserResponseDTO>(user));
    }

    // =========================
    // UPDATE
    // =========================
    public async Task<Result<UserResponseDTO>> Update(int id, UserRequestDTO dto)
    {
        using var span = _activitySource.StartActivity("UpdateUser");
        span?.SetTag("user.id", id);

        var stopwatch = Stopwatch.StartNew();

        _logger.LogInformation("Updating user {UserId}", id);

        var user = await _uow.Users.GetByIdAsync(id);

        if (user == null)
        {
            _logger.LogWarning("User {UserId} not found for update", id);
            return Result<UserResponseDTO>.Ok(null);
        }

        // Credential changes must revoke every previously issued JWT: rotate
        // the SecurityStamp when the login email changes or a new password is
        // provided (empty PasswordHash means "keep current password").
        var emailChanged = !string.Equals(
            user.Email, dto.Email?.Trim(), StringComparison.OrdinalIgnoreCase);
        var passwordChanged = !string.IsNullOrWhiteSpace(dto.PasswordHash);

        // Deactivating an account revokes its tokens the same way. It used
        // not to. A new sign-in was refused, and the per-request check
        // refuses an inactive user once it reads the row — but it reads the
        // cached stamp first, and nothing invalidated that entry properly:
        // the "users" list invalidation below happens to sweep it, but a
        // request that had read the user just before the commit could store
        // it again just after, and the token worked until it expired. And
        // reactivating the account brought every old token back, since a
        // token is good for as long as its stamp is. A new stamp, with the
        // stamp cache's own invalidation after the commit, ends them all at
        // once, and is still new after a reactivation, so the user signs in
        // afresh.
        //
        // Only on the way out: reactivating, like any edit that leaves the
        // account active and its credentials and role alone, keeps the stamp.
        // An omitted IsActive (null) keeps the account as it is, so it is
        // never a deactivation.
        var deactivated = user.IsActive && dto.IsActive == false;

        // A change of role ends the sessions too, in either direction. The
        // role travels in the token (TokenService writes it as the role
        // claim) and [Authorize(Roles = "Admin")] and User.IsInRole read it
        // from there, never from the row, so an admin demoted to client went
        // on passing every admin check with the tokens they already held,
        // until they logged out or the token expired — up to 30 days with
        // "remember me". A new stamp makes them sign in again, and the token
        // they get then carries the role they have now. A promotion rotates
        // as well: the old token only claims less than the user may do, but
        // one rule for every role change is simpler to trust than a
        // judgement about which direction is harmless, and signing in again
        // is a small price for a change an admin makes rarely.
        //
        // The linked customer and barber are not in the token, so a change
        // to them leaves the stamp alone. Every check that uses them
        // (AppointmentAccessService, and the controllers that look up the
        // caller's own customer) reads them from the user's row on each
        // request — straight from the database, or through the "users" cache
        // that this update invalidates after its commit — so the very next
        // request already acts on the new link, and a token from before has
        // nothing stale to offer. Rotating for them would only sign the user
        // out each time an admin links their account to a customer record.
        //
        // An omitted role (null) keeps the one the user has, so it is not a
        // change.
        var previousRole = user.UserRole;
        var roleChanged = dto.UserRole is { } requestedRole && requestedRole != previousRole;

        var revokeTokens = emailChanged || passwordChanged || deactivated || roleChanged;

        _mapper.Map(dto, user);

        if (revokeTokens)
            user.SecurityStamp = Guid.NewGuid().ToString("N");

        _uow.Users.Update(user);
        await _uow.SaveAsync();

        if (revokeTokens)
        {
            await _stamps.InvalidateCacheAsync(id);

            if (deactivated)
                _logger.LogInformation("User {UserId} deactivated — tokens revoked", id);
            else if (roleChanged)
                _logger.LogInformation(
                    "User {UserId} role changed from {PreviousRole} to {Role} — tokens revoked",
                    id, previousRole, user.UserRole);
            else
                _logger.LogInformation("User {UserId} credentials changed — tokens revoked", id);
        }

        await InvalidateAndNotifyAsync("users", "UsersChanged");

        stopwatch.Stop();

        _operationDuration.Record(
            stopwatch.Elapsed.TotalMilliseconds,
            new TagList { { "operation", "update" } });

        _logger.LogInformation(
            "User {UserId} updated in {ElapsedMs}ms",
            id, stopwatch.Elapsed.TotalMilliseconds);

        return Result<UserResponseDTO>.Ok(_mapper.Map<UserResponseDTO>(user));
    }

    // =========================
    // DELETE
    // =========================
    public async Task<Result<UserResponseDTO>> Delete(int id)
    {
        using var span = _activitySource.StartActivity("DeleteUser");
        span?.SetTag("user.id", id);

        _logger.LogInformation("Deleting user {UserId}", id);

        var user = await _uow.Users.GetByIdAsync(id);

        if (user == null)
        {
            _logger.LogWarning("User {UserId} not found for deletion", id);
            return Result<UserResponseDTO>.Ok(null);
        }

        _uow.Users.Delete(user);
        try
        {
            await _uow.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} could not be deleted — likely has linked records", id);
            return Result<UserResponseDTO>.Fail("Cannot delete this user: it has linked records.");
        }

        // The row is gone, and its stamp with it, so a check that reads the
        // database refuses every token the user held. But the check reads
        // the cached stamp first, and the "users" sweep below can miss one
        // stored just after it by a request that read the user just before
        // the commit; that copy kept the token working until it expired.
        // The stamp cache's own invalidation closes that, as on a
        // deactivation. Only once the delete is committed: a refused one
        // leaves the user, and their sessions, as they were.
        await _stamps.InvalidateCacheAsync(id);

        await InvalidateAndNotifyAsync("users", "UsersChanged");

        _usersDeleted.Add(1);

        _logger.LogInformation("User {UserId} deleted successfully", id);

        return Result<UserResponseDTO>.Ok(null);
    }
}
