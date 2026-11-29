using AutoMapper;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;

namespace BarberShop.Tests.Database;

/// <summary>
/// What a token holder sees when an admin deactivates or deletes their
/// account, or changes its role: the check every authenticated request makes
/// (SecurityStampService.ValidateAsync, from OnTokenValidated) must refuse
/// their token on the very next request — while the stamp it read a moment
/// ago is still in the cache — and must go on refusing it after the account
/// is reactivated. A token is a role claim as well as a stamp, so one that
/// outlived a demotion went on passing the Admin checks.
///
/// Through the real services, a real database (SQLite) and one cache shared
/// by every request, as Redis is. Each request gets its own unit of work, as
/// it does in the API, so nothing is answered from a context that saw the
/// user before the change.
/// </summary>
public sealed class UserSessionRevocationTests : IDisposable
{
    private readonly SqliteTestDatabase _db = new();
    private readonly PausableCache _redis = new(new InMemoryRedisService());

    /// <summary>
    /// The shared cache, able to hold the next stamp check at the moment it
    /// stores what it read from the database — to put a deactivation or a
    /// delete in between.
    /// </summary>
    private sealed class PausableCache(IRedisService inner) : IRedisService
    {
        private TaskCompletionSource? _reached;
        private TaskCompletionSource? _release;

        public (Task Reached, TaskCompletionSource Release) HoldNextStampStore()
        {
            _reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return (_reached.Task, _release);
        }

        public async Task SetAsync<T>(string key, T value, TimeSpan? expiry = null)
        {
            if (key.StartsWith("users:stamp:", StringComparison.Ordinal) && _release is { } release)
            {
                _release = null;
                _reached!.SetResult();
                await release.Task;
            }

            await inner.SetAsync(key, value, expiry);
        }

        public Task<T?> GetAsync<T>(string key) => inner.GetAsync<T>(key);
        public Task RemoveAsync(string key) => inner.RemoveAsync(key);
        public Task InvalidateByPrefixAsync(string prefix) => inner.InvalidateByPrefixAsync(prefix);
        public Task<long> GetPrefixVersionAsync(string prefix) => inner.GetPrefixVersionAsync(prefix);
    }
    private readonly IMapper _mapper = new MapperConfiguration(
        cfg => cfg.AddProfile<MappingProfile>(), NullLoggerFactory.Instance).CreateMapper();

    public void Dispose() => _db.Dispose();

    private const string Email = "emily@example.com";

    private readonly TokenService _tokens = new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Key"] = "unit-test-signing-key-at-least-32-characters-long",
            ["Jwt:Issuer"] = "barbershop-tests",
            ["Jwt:Audience"] = "barbershop-tests",
        })
        .Build());

    private async Task<(int Id, string Stamp)> SeedUserAsync(UserRoles role = UserRoles.Client)
    {
        using var context = _db.NewContext();
        var user = new User
        {
            Email = Email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password123"),
            UserRole = role,
            IsActive = true,
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return (user.Id, user.SecurityStamp);
    }

    private async Task<string> StoredStampAsync(int userId)
    {
        using var context = _db.NewContext();
        return (await context.Users.AsNoTracking().SingleAsync(u => u.Id == userId)).SecurityStamp;
    }

    // Signing in: the token TokenService issues for the account as it is
    // stored now, and the two claims that matter here.
    private async Task<(string Role, string Stamp)> SignInAsync(int userId)
    {
        using var context = _db.NewContext();
        var user = await context.Users.AsNoTracking().SingleAsync(u => u.Id == userId);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(_tokens.GenerateToken(user));
        return (
            jwt.Claims.Single(c => c.Type == ClaimTypes.Role).Value,
            jwt.Claims.Single(c => c.Type == "stamp").Value);
    }

    // One authenticated request carrying a token with this stamp.
    private async Task<bool> TokenIsAcceptedAsync(int userId, string stamp)
    {
        using var uow = _db.NewUnitOfWork();
        var stamps = new SecurityStampService(uow, _redis, NullLogger<SecurityStampService>.Instance);
        return await stamps.ValidateAsync(userId, stamp);
    }

    // One admin request to the users endpoints.
    private async Task AsAdminAsync(Func<UsersService, Task> action)
    {
        using var uow = _db.NewUnitOfWork();
        var stamps = new SecurityStampService(uow, _redis, NullLogger<SecurityStampService>.Instance);
        var users = new UsersService(
            uow, _mapper, _redis, new Mock<INotificationPublisher>().Object,
            NullLogger<UsersService>.Instance, stamps);
        await action(users);
    }

    // The admin users form saving the account with its email and password
    // left as they are.
    private static UserRequestDTO Edit(bool isActive, UserRoles role = UserRoles.Client) => new()
    {
        Email = Email,
        PasswordHash = "",
        UserRole = role,
        IsActive = isActive,
    };

    [Fact]
    public async Task Deactivating_RefusesTheUsersTokenAtOnce_ThoughItsStampIsCached()
    {
        var (id, stamp) = await SeedUserAsync();
        (await TokenIsAcceptedAsync(id, stamp)).Should().BeTrue("and its stamp is now cached");

        await AsAdminAsync(users => users.Update(id, Edit(isActive: false)));

        (await TokenIsAcceptedAsync(id, stamp)).Should().BeFalse();
    }

    [Fact]
    public async Task Reactivating_DoesNotBringTheOldTokenBack()
    {
        var (id, stamp) = await SeedUserAsync();
        await TokenIsAcceptedAsync(id, stamp);

        await AsAdminAsync(users => users.Update(id, Edit(isActive: false)));
        await AsAdminAsync(users => users.Update(id, Edit(isActive: true)));

        (await TokenIsAcceptedAsync(id, stamp)).Should().BeFalse();
        // Signing in again gives a token with the stamp the account has now,
        // and that one works.
        (await TokenIsAcceptedAsync(id, await StoredStampAsync(id))).Should().BeTrue();
    }

    [Fact]
    public async Task Deleting_RefusesTheUsersTokenAtOnce_ThoughItsStampIsCached()
    {
        var (id, stamp) = await SeedUserAsync();
        (await TokenIsAcceptedAsync(id, stamp)).Should().BeTrue("and its stamp is now cached");

        await AsAdminAsync(users => users.Delete(id));

        (await TokenIsAcceptedAsync(id, stamp)).Should().BeFalse();
    }

    // The window the cache leaves open. A request reads the user — still
    // active — from the database just before the deactivation commits, and
    // stores that stamp in the cache just after it. The "users" list
    // invalidation every user write makes also sweeps the stamp keys, which
    // is why the tests above passed even before deactivation revoked
    // anything; but a sweep that runs before the store cannot remove it.
    // Without the stamp's own version bump the stored stamp was the answer
    // for the rest of its TTL, and the deactivated user's token went on
    // working. The racing request itself may still say yes — it read the row
    // first — but no request after the deactivation may.
    [Theory]
    [InlineData("deactivate")]
    [InlineData("delete")]
    [InlineData("demote")]
    public async Task ARequestThatReadTheUserBeforeTheChange_DoesNotKeepTheTokenAlivePastIt(string change)
    {
        var (id, stamp) = await SeedUserAsync(change == "demote" ? UserRoles.Admin : UserRoles.Client);

        var (reached, release) = _redis.HoldNextStampStore();
        var racingRequest = TokenIsAcceptedAsync(id, stamp);
        await reached;

        await AsAdminAsync(users => change switch
        {
            "delete" => users.Delete(id),
            "demote" => users.Update(id, Edit(isActive: true, UserRoles.Client)),
            _ => users.Update(id, Edit(isActive: false)),
        });

        release.SetResult();
        (await racingRequest).Should().BeTrue("it read the user before the change");

        (await TokenIsAcceptedAsync(id, stamp)).Should().BeFalse();
    }

    // The role is in the token, and the Admin checks read it there. A change
    // of role used to keep the stamp, so an admin demoted to client went on
    // passing them with every token they held, until they logged out or it
    // expired — up to 30 days. Both directions end the sessions; the token
    // the user gets on signing in again carries the role they have now.
    [Theory]
    [InlineData(UserRoles.Admin, UserRoles.Client)]
    [InlineData(UserRoles.Client, UserRoles.Admin)]
    public async Task ChangingTheRole_RefusesTheTokenIssuedBeforeIt_ThoughItsStampIsCached(
        UserRoles from, UserRoles to)
    {
        var (id, _) = await SeedUserAsync(from);
        var before = await SignInAsync(id);
        before.Role.Should().Be(from.ToString());
        (await TokenIsAcceptedAsync(id, before.Stamp)).Should().BeTrue("and its stamp is now cached");

        await AsAdminAsync(users => users.Update(id, Edit(isActive: true, to)));

        (await TokenIsAcceptedAsync(id, before.Stamp)).Should().BeFalse();

        var after = await SignInAsync(id);
        after.Role.Should().Be(to.ToString());
        (await TokenIsAcceptedAsync(id, after.Stamp)).Should().BeTrue();
    }

    [Fact]
    public async Task AnEditThatLeavesIsActiveOut_DoesNotReactivateTheAccount()
    {
        // isActive used to default to true, so any PUT that left it out —
        // an API client changing only the role — switched a deactivated
        // account back on, and it could sign in again. Omitted now means
        // "unchanged".
        var (id, _) = await SeedUserAsync();
        await AsAdminAsync(users => users.Update(id, Edit(isActive: false)));

        var withoutIsActive = JsonSerializer.Deserialize<UserRequestDTO>(
            $$"""{ "email": "{{Email}}", "passwordHash": "", "userRole": 0 }""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        await AsAdminAsync(users => users.Update(id, withoutIsActive));

        using (var context = _db.NewContext())
            (await context.Users.AsNoTracking().SingleAsync(u => u.Id == id)).IsActive.Should().BeFalse();
        // Even a token with the stamp the account has now is refused: it is
        // still switched off.
        (await TokenIsAcceptedAsync(id, (await SignInAsync(id)).Stamp)).Should().BeFalse();
    }

    [Fact]
    public async Task AnEditThatLeavesUserRoleOut_KeepsTheAdminAndTheirSession()
    {
        // userRole used to be read as Client when the body left it out, so
        // such a PUT demoted an admin — and, since a role change now ends
        // the sessions, signed them out as well.
        var (id, _) = await SeedUserAsync(UserRoles.Admin);
        var token = await SignInAsync(id);
        await TokenIsAcceptedAsync(id, token.Stamp);

        var withoutUserRole = JsonSerializer.Deserialize<UserRequestDTO>(
            $$"""{ "email": "{{Email}}", "passwordHash": "", "isActive": true }""",
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        await AsAdminAsync(users => users.Update(id, withoutUserRole));

        (await SignInAsync(id)).Role.Should().Be(nameof(UserRoles.Admin));
        (await TokenIsAcceptedAsync(id, token.Stamp)).Should().BeTrue();
    }

    [Fact]
    public async Task ChangingOnlyTheLinkedRecords_KeepsTheTokenWorking()
    {
        // Not claims in the token: the checks read them from the row, so
        // the next request already sees the new link.
        var (id, stamp) = await SeedUserAsync();
        await TokenIsAcceptedAsync(id, stamp);
        int customerId;
        using (var context = _db.NewContext())
        {
            var customer = new Customer { Name = "Emily", Email = Email };
            context.Customers.Add(customer);
            await context.SaveChangesAsync();
            customerId = customer.Id;
        }

        var edit = Edit(isActive: true);
        edit.CustomerId = customerId;
        await AsAdminAsync(users => users.Update(id, edit));

        (await TokenIsAcceptedAsync(id, stamp)).Should().BeTrue();
    }

    [Fact]
    public async Task AnEditThatLeavesTheAccountActive_KeepsTheTokenWorking()
    {
        var (id, stamp) = await SeedUserAsync();
        await TokenIsAcceptedAsync(id, stamp);

        await AsAdminAsync(users => users.Update(id, Edit(isActive: true)));

        (await TokenIsAcceptedAsync(id, stamp)).Should().BeTrue();
    }
}
