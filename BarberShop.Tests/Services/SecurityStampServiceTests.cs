using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Models;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Linq.Expressions;

namespace BarberShop.Tests.Services;

public class SecurityStampServiceTests
{
    private const int UserId = 5;

    private readonly Mock<IUserRepository> _users = new();
    private readonly SecurityStampService _sut;

    // The user's row. Each database read returns a copy of it as it is at
    // that moment, as a query would.
    private string _storedStamp = "old-stamp";
    private bool _storedIsActive = true;

    // Set to pause the next database read after it has read the row, before
    // the check stores what it read.
    private TaskCompletionSource? _readHasHappened;
    private TaskCompletionSource? _releaseRead;

    public SecurityStampServiceTests()
    {
        _users
            .Setup(r => r.GetByIdAsync(UserId, It.IsAny<Expression<Func<User, object>>[]>()))
            .Returns(async () =>
            {
                var snapshot = new User { Id = UserId, SecurityStamp = _storedStamp, IsActive = _storedIsActive };

                if (_releaseRead is { } release)
                {
                    _releaseRead = null;
                    _readHasHappened!.SetResult();
                    await release.Task;
                }

                return snapshot;
            });

        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.Users).Returns(_users.Object);

        _sut = new SecurityStampService(
            uow.Object, new InMemoryRedisService(), NullLogger<SecurityStampService>.Instance);
    }

    // What a logout or a password change does: commit the new stamp, then
    // invalidate.
    private async Task RotateAsync(string newStamp)
    {
        _storedStamp = newStamp;
        await _sut.InvalidateCacheAsync(UserId);
    }

    [Fact]
    public async Task Validate_ServesTheStampFromTheCacheAfterTheFirstRead()
    {
        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeTrue();
        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeTrue();

        _users.Verify(r => r.GetByIdAsync(UserId, It.IsAny<Expression<Func<User, object>>[]>()), Times.Once);
    }

    [Fact]
    public async Task Validate_AfterARotation_RejectsTheOldStamp()
    {
        await _sut.ValidateAsync(UserId, "old-stamp");

        await RotateAsync("new-stamp");

        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeFalse();
        (await _sut.ValidateAsync(UserId, "new-stamp")).Should().BeTrue();
    }

    // The race: a check reads the stamp from the database, a logout commits
    // a new one and invalidates, and only then does the check store the
    // stamp it read. With a plain key that stamp was the cached answer for
    // the next minute, and the token the logout revoked went on working.
    // The racing check itself may still say yes — it read the row before
    // the logout — but no check after the logout may.
    [Fact]
    public async Task Validate_ThatReadTheStampBeforeALogout_DoesNotCacheItPastTheLogout()
    {
        _readHasHappened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readHasHappened = _readHasHappened.Task;
        var releaseRead = _releaseRead;

        var racingCheck = _sut.ValidateAsync(UserId, "old-stamp");
        await readHasHappened;

        await RotateAsync("new-stamp");

        releaseRead.SetResult();
        (await racingCheck).Should().BeTrue();

        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeFalse();
        (await _sut.ValidateAsync(UserId, "new-stamp")).Should().BeTrue();
    }

    [Fact]
    public async Task InvalidateCache_ForOneUser_LeavesAnotherUsersEntryCached()
    {
        // Per-user prefixes, with a ':' after the id, so invalidating user 5
        // does not sweep user 50's entry as well.
        const int otherUser = 50;
        _users
            .Setup(r => r.GetByIdAsync(otherUser, It.IsAny<Expression<Func<User, object>>[]>()))
            .ReturnsAsync(new User { Id = otherUser, SecurityStamp = "other-stamp", IsActive = true });

        await _sut.ValidateAsync(otherUser, "other-stamp");
        await _sut.InvalidateCacheAsync(UserId);
        await _sut.ValidateAsync(otherUser, "other-stamp");

        _users.Verify(r => r.GetByIdAsync(otherUser, It.IsAny<Expression<Func<User, object>>[]>()), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task Validate_ATokenWithoutAStamp_IsRejected(string? stamp)
    {
        (await _sut.ValidateAsync(UserId, stamp)).Should().BeFalse();
    }

    [Fact]
    public async Task Validate_AnInactiveUser_IsRejected()
    {
        _storedIsActive = false;

        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeFalse();
    }

    // The cached entry is only the stamp: whether the user is active is read
    // on a miss. So a user deactivated while their stamp is cached is
    // refused on the next request only because the deactivation invalidates
    // the cache after its commit (UsersService.Update) — the next check then
    // misses, reads the row, and finds it inactive, without waiting out the
    // TTL. The deactivation also rotates the stamp, so a reactivation does
    // not make the token good again; that half is in UsersServiceTests and
    // Database/UserSessionRevocationTests.
    [Fact]
    public async Task Validate_AfterADeactivationIsCommittedAndInvalidated_RejectsTheCachedStamp()
    {
        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeTrue();

        _storedIsActive = false;
        await _sut.InvalidateCacheAsync(UserId);

        (await _sut.ValidateAsync(UserId, "old-stamp")).Should().BeFalse();
    }

    [Fact]
    public async Task InvalidateCache_WhenRedisIsDown_DoesNotThrow()
    {
        // Called after the new stamp is committed: a Redis outage must not
        // turn a logout or a password change that happened into a 500.
        var redis = new Mock<IRedisService>();
        redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .ThrowsAsync(new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect, "Redis is down"));
        var sut = new SecurityStampService(
            new Mock<IUnitOfWork>().Object, redis.Object, NullLogger<SecurityStampService>.Instance);

        await sut.Invoking(s => s.InvalidateCacheAsync(UserId)).Should().NotThrowAsync();
    }
}
