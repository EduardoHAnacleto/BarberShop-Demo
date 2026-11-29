using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BarberShop.Tests.Services;

public class AuthServiceTests
{
    // =========================
    // SETUP
    // =========================
    private readonly Mock<IUnitOfWork> _uow;
    private readonly Mock<IUserRepository> _userRepo;
    private readonly Mock<ICustomerRepository> _customerRepo;
    private readonly Mock<ISecurityStampService> _stamps;
    private readonly Mock<IRedisService> _redis;
    private readonly Mock<IEmailService> _emailService;
    private readonly Mock<IGoogleTokenValidator> _google;
    private readonly Mock<INotificationPublisher> _notifications;
    private readonly TokenService _tokenService;
    private readonly IConfiguration _config;
    private readonly AuthService _sut;

    public AuthServiceTests()
    {
        _userRepo = new Mock<IUserRepository>();
        _customerRepo = new Mock<ICustomerRepository>();

        _uow = new Mock<IUnitOfWork>();
        _uow.Setup(u => u.Users).Returns(_userRepo.Object);
        _uow.Setup(u => u.Customers).Returns(_customerRepo.Object);
        _uow.Setup(u => u.SaveAsync()).ReturnsAsync(1);

        _stamps = new Mock<ISecurityStampService>();
        _stamps.Setup(s => s.InvalidateCacheAsync(It.IsAny<int>()))
            .Returns(Task.CompletedTask);

        // AuthService invalidates the cached users list when it locks or
        // unlocks an account, so the list the admin page reads stops
        // disagreeing with what the login endpoint enforces.
        _redis = new Mock<IRedisService>();
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _emailService = new Mock<IEmailService>();
        _emailService
            .Setup(e => e.SendAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        // Google's signature check, replaced per test with the identity the
        // token is supposed to carry. Unconfigured, it returns null and any
        // Google test that forgot to set it up fails loudly.
        _google = new Mock<IGoogleTokenValidator>();

        // Signup and unlock tell admin pages that are already open to
        // refetch, as every UsersService/CustomersService write does.
        _notifications = new Mock<INotificationPublisher>();
        _notifications.Setup(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _config = BuildConfig(googleClientId: GoogleClientId);
        _tokenService = new TokenService(_config);

        _sut = new AuthService(
            _uow.Object,
            _tokenService,
            NullLogger<AuthService>.Instance,
            _config,
            _stamps.Object,
            _emailService.Object,
            _redis.Object,
            _google.Object,
            _notifications.Object);
    }

    private const string GoogleClientId = "test-client-id.apps.googleusercontent.com";

    private static IConfiguration BuildConfig(string? googleClientId = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwt:Key"]              = "BarberShopSuperSecretKeyForTests32Chars!",
            ["Jwt:Issuer"]           = "BarberShop.API",
            ["Jwt:Audience"]         = "BarberShop.Client",
            ["Jwt:ExpiresInMinutes"] = "60"
        };

        if (googleClientId != null)
            values["Google:ClientId"] = googleClientId;

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }

    // =========================
    // HELPERS
    // =========================
    private static User MakeUser(
        int id = 1,
        string email = "john@barbershop.com",
        string password = "password123",
        bool isActive = true,
        int failedAttempts = 0,
        DateTime? lockoutEnd = null) => new()
        {
            Id = id,
            Email = email,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(password),
            UserRole = UserRoles.Client,
            IsActive = isActive,
            FailedLoginAttempts = failedAttempts,
            LockoutEnd = lockoutEnd,
            CreatedAt = DateTime.UtcNow
        };

    private static LoginDTO MakeLoginDTO(
        string email = "john@barbershop.com",
        string password = "password123") => new()
        {
            Email = email,
            Password = password
        };

    // =========================
    // LOGIN — SUCCESS
    // =========================

    [Fact]
    public async Task LoginAsync_WithValidCredentials_ReturnsSuccessWithToken()
    {
        // Arrange
        var user = MakeUser();

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO());

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        result.Data.Email.Should().Be("john@barbershop.com");
        result.Data.UserRole.Should().Be(UserRoles.Client.ToString());
    }

    [Fact]
    public async Task LoginAsync_WithValidCredentials_ResetsFailedAttemptsAndLockout()
    {
        // Arrange
        var user = MakeUser(failedAttempts: 3);

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        await _sut.LoginAsync(MakeLoginDTO());

        // Assert
        user.FailedLoginAttempts.Should().Be(0);
        user.LockoutEnd.Should().BeNull();

        _userRepo.Verify(r =>
            r.Update(It.Is<User>(u => u.FailedLoginAttempts == 0),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    // =========================
    // LOGIN — USER NOT FOUND / INACTIVE
    // =========================

    [Fact]
    public async Task LoginAsync_WhenUserNotFound_ReturnsFail()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByEmailAsync(It.IsAny<string>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO());

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid credentials");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task LoginAsync_WhenUserIsInactive_ReturnsFail()
    {
        // Arrange
        var user = MakeUser(isActive: false);

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO());

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid credentials");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // LOGIN — LOCKOUT
    // =========================

    [Fact]
    public async Task LoginAsync_WhenAccountIsLocked_ReturnsFail()
    {
        // Arrange
        var user = MakeUser(lockoutEnd: DateTime.UtcNow.AddMinutes(10));

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO());

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Account is locked");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task LoginAsync_WhenLockoutExpired_AllowsLogin()
    {
        // Arrange — lockout no passado
        var user = MakeUser(lockoutEnd: DateTime.UtcNow.AddMinutes(-1));

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO());

        // Assert
        result.Success.Should().BeTrue();
    }

    // =========================
    // LOGIN — WRONG PASSWORD
    // =========================

    [Fact]
    public async Task LoginAsync_WithWrongPassword_IncreasesFailedAttempts()
    {
        // Arrange
        var user = MakeUser(failedAttempts: 0);

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO(password: "wrongpassword"));

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid credentials");
        user.FailedLoginAttempts.Should().Be(1);
        user.LockoutEnd.Should().BeNull();

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    // A first-time Google user is stored with no password at all
    // (PasswordHash = ""). BCrypt.Verify throws on an empty hash, so a
    // password attempt on such an account came back as an exception — a
    // response that told the caller "this is a Google-only account" — and
    // skipped the failed-attempt counter.
    private static User MakeGoogleOnlyUser(int failedAttempts = 0)
    {
        var user = MakeUser(failedAttempts: failedAttempts);
        user.PasswordHash = string.Empty;
        user.GoogleId = "google-subject-123";
        return user;
    }

    [Fact]
    public async Task LoginAsync_OnAnAccountWithNoPassword_FailsLikeAWrongPassword()
    {
        var user = MakeGoogleOnlyUser();
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);

        var result = await _sut.LoginAsync(MakeLoginDTO(password: "anything123"));

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid credentials");
        // Counted like any wrong password, so the account behaves the same
        // way at the fifth attempt too.
        user.FailedLoginAttempts.Should().Be(1);
    }

    [Fact]
    public async Task LoginAsync_OnAnAccountWithNoPassword_LocksAtFiveAttemptsLikeAnyOther()
    {
        var user = MakeGoogleOnlyUser(failedAttempts: 4);
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);

        var result = await _sut.LoginAsync(MakeLoginDTO(password: "anything123"));

        result.Error.Should().Be("Invalid credentials");
        user.LockoutEnd.Should().NotBeNull();
    }

    // =========================
    // LOGIN — EVERY "INVALID CREDENTIALS" COSTS A PASSWORD CHECK
    // =========================
    // An unknown or inactive address, and an account with no password, were
    // refused without running BCrypt at all, in well under a millisecond. A
    // wrong password costs a full verify. Same message, very different time:
    // enough to tell, by timing the endpoint, which addresses have accounts
    // and which of those sign in only with Google. Those paths now verify
    // against a dummy hash made with the same work factor.

    [Theory]
    [InlineData("unknown")]
    [InlineData("inactive")]
    [InlineData("no password")]
    public async Task LoginAsync_WhenThereIsNoRealHashToCheck_StillAnswersInvalidCredentials(string account)
    {
        // The dummy check runs and its answer is thrown away: it must never
        // let anyone in, whatever password is sent.
        var user = account switch
        {
            "unknown" => null,
            "inactive" => MakeUser(isActive: false),
            _ => MakeGoogleOnlyUser(),
        };
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);

        var result = await _sut.LoginAsync(MakeLoginDTO(password: "password123"));

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid credentials");
        result.Data.Should().BeNull();
    }

    [Fact]
    public async Task LoginAsync_RefusingAnUnknownAddressOrAnAccountWithNoPassword_TakesAboutAsLongAsAWrongPassword()
    {
        // Coarse on purpose, so it cannot flake: without the dummy check the
        // fast paths were three orders of magnitude quicker than a BCrypt
        // verify, and this only asks that they take at least a quarter as
        // long. Measurements are interleaved so that a busy machine slows
        // all three kinds alike, and the median of each is compared.
        var known = MakeUser();
        var googleOnly = MakeGoogleOnlyUser();
        googleOnly.Email = "google@barbershop.com";
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(known);
        _userRepo.Setup(r => r.GetByEmailAsync("google@barbershop.com")).ReturnsAsync(googleOnly);
        _userRepo.Setup(r => r.GetByEmailAsync("nobody@barbershop.com")).ReturnsAsync((User?)null);

        async Task<double> TimeAsync(string email)
        {
            // Never let the counter reach the lockout, which answers without
            // any check and would skew the comparison.
            known.FailedLoginAttempts = 0;
            googleOnly.FailedLoginAttempts = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = await _sut.LoginAsync(MakeLoginDTO(email: email, password: "wrongpassword"));
            watch.Stop();
            result.Error.Should().Be("Invalid credentials");
            return watch.Elapsed.TotalMilliseconds;
        }

        // Warm-up: JIT, and the dummy hash is made on first use.
        await TimeAsync("john@barbershop.com");
        await TimeAsync("nobody@barbershop.com");

        var wrongPassword = new List<double>();
        var unknown = new List<double>();
        var noPassword = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            wrongPassword.Add(await TimeAsync("john@barbershop.com"));
            unknown.Add(await TimeAsync("nobody@barbershop.com"));
            noPassword.Add(await TimeAsync("google@barbershop.com"));
        }

        static double Median(List<double> values) => values.Order().ElementAt(values.Count / 2);
        var floor = Median(wrongPassword) * 0.25;
        Median(unknown).Should().BeGreaterThan(floor, "an unknown address must cost a password check too");
        Median(noPassword).Should().BeGreaterThan(floor, "an account with no password must cost a password check too");
    }

    [Fact]
    public async Task LoginAsync_WhenFailedAttemptsReachFive_LocksAccount()
    {
        // Arrange — já está em 4 tentativas, a próxima trava
        var user = MakeUser(failedAttempts: 4);

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO(password: "wrongpassword"));

        // Assert
        result.Success.Should().BeFalse();
        user.FailedLoginAttempts.Should().Be(5);
        user.LockoutEnd.Should().NotBeNull();
        user.LockoutEnd.Should().BeCloseTo(
            DateTime.UtcNow.AddMinutes(15), TimeSpan.FromSeconds(5));
    }

    private void SetupRedisDown() =>
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .ThrowsAsync(new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect, "redis is down"));

    [Fact]
    public async Task LoginAsync_WhenRedisIsDownAsTheAccountLocks_StillAnswersInvalidCredentials()
    {
        // The fifth wrong password locks the account and clears the cached
        // users list. With Redis unreachable that call threw, and the login
        // endpoint answered 500 instead of "Invalid credentials".
        var user = MakeUser(failedAttempts: 4);
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);
        SetupRedisDown();

        var result = await _sut.LoginAsync(MakeLoginDTO(password: "wrongpassword"));

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid credentials");
        user.LockoutEnd.Should().NotBeNull();
        _uow.Verify(u => u.SaveAsync(), Times.Once);
        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
    }

    [Fact]
    public async Task LoginAsync_WhenRedisIsDownAsALockoutClears_StillSignsIn()
    {
        // A correct password after earlier failures resets the counter and
        // clears the cached list. A Redis outage there kept the user out
        // entirely, with a 500, although the password was right.
        var user = MakeUser(failedAttempts: 2);
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);
        SetupRedisDown();

        var result = await _sut.LoginAsync(MakeLoginDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        user.FailedLoginAttempts.Should().Be(0);
        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
    }

    // =========================
    // LOGOUT
    // =========================

    [Fact]
    public async Task LogoutAsync_WhenUserExists_RotatesStampAndInvalidatesCache()
    {
        // Arrange
        var user = MakeUser();
        var originalStamp = user.SecurityStamp;

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LogoutAsync(1);

        // Assert — a new stamp means every previously issued JWT stops validating.
        result.Success.Should().BeTrue();
        result.Data.Should().BeTrue();
        user.SecurityStamp.Should().NotBe(originalStamp);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
        _stamps.Verify(s => s.InvalidateCacheAsync(1), Times.Once);
    }

    // =========================
    // CHANGE PASSWORD
    // =========================

    [Fact]
    public async Task ChangePassword_WithCorrectCurrentPassword_UpdatesHashAndRotatesStamp()
    {
        // Arrange
        var user = MakeUser(password: "OldPass@123");
        var originalStamp = user.SecurityStamp;
        var originalHash = user.PasswordHash;

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.ChangePasswordAsync(1, "OldPass@123", "NewPass@456");

        // Assert — new hash verifies, old sessions revoked.
        result.Success.Should().BeTrue();
        user.PasswordHash.Should().NotBe(originalHash);
        BCrypt.Net.BCrypt.Verify("NewPass@456", user.PasswordHash).Should().BeTrue();
        user.SecurityStamp.Should().NotBe(originalStamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(1), Times.Once);
        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task ChangePassword_WithWrongCurrentPassword_Fails()
    {
        var user = MakeUser(password: "OldPass@123");
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        var result = await _sut.ChangePasswordAsync(1, "WrongPass", "NewPass@456");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Current password is incorrect");
        _uow.Verify(u => u.SaveAsync(), Times.Never);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task ChangePassword_OnAnAccountWithNoPassword_FailsLikeAWrongPassword()
    {
        var user = MakeGoogleOnlyUser();
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        var result = await _sut.ChangePasswordAsync(1, "anything123", "NewPass@456");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Current password is incorrect");
        user.PasswordHash.Should().BeEmpty();
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task ChangePassword_WithTooShortNewPassword_Fails()
    {
        var user = MakeUser(password: "OldPass@123");
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        var result = await _sut.ChangePasswordAsync(1, "OldPass@123", "short");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("New password must be at least 8 characters");
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task ChangePassword_WhenUserNotFound_Fails()
    {
        _userRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User?)null);

        var result = await _sut.ChangePasswordAsync(99, "any", "NewPass@456");

        result.Success.Should().BeFalse();
    }

    // =========================
    // FORGOT / RESET PASSWORD
    // =========================

    [Fact]
    public async Task ForgotPasswordAsync_WhenEmailExists_IssuesTokenAndSendsEmail()
    {
        var user = MakeUser();
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);

        await _sut.ForgotPasswordAsync("john@barbershop.com");

        user.PasswordResetToken.Should().NotBeNullOrEmpty();
        user.PasswordResetTokenExpiresAt.Should().NotBeNull();
        user.PasswordResetTokenExpiresAt.Should().BeCloseTo(DateTime.UtcNow.AddHours(1), TimeSpan.FromMinutes(1));
        _uow.Verify(u => u.SaveAsync(), Times.Once);
        _emailService.Verify(e => e.SendAsync(
            "john@barbershop.com", "john@barbershop.com", It.IsAny<string>(), It.IsAny<string>()),
            Times.Once);
    }

    [Fact]
    public async Task ForgotPasswordAsync_WhenEmailDoesNotExist_DoesNotSendEmailOrThrow()
    {
        _userRepo.Setup(r => r.GetByEmailAsync("nobody@barbershop.com")).ReturnsAsync((User?)null);

        // Must not reveal (via exception or behavior difference) that the email is unknown.
        await _sut.ForgotPasswordAsync("nobody@barbershop.com");

        _emailService.Verify(e => e.SendAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task ForgotPasswordAsync_WhenAccountInactive_DoesNotSendEmail()
    {
        var user = MakeUser(isActive: false);
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(user);

        await _sut.ForgotPasswordAsync("john@barbershop.com");

        _emailService.Verify(e => e.SendAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()),
            Times.Never);
    }

    [Fact]
    public async Task ResetPasswordAsync_WithValidToken_UpdatesPasswordAndRotatesStamp()
    {
        var user = MakeUser();
        var originalStamp = user.SecurityStamp;
        user.PasswordResetToken = "valid-token";
        user.PasswordResetTokenExpiresAt = DateTime.UtcNow.AddMinutes(30);

        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync([user]);

        var result = await _sut.ResetPasswordAsync("valid-token", "BrandNewPass@1");

        result.Success.Should().BeTrue();
        BCrypt.Net.BCrypt.Verify("BrandNewPass@1", user.PasswordHash).Should().BeTrue();
        user.PasswordResetToken.Should().BeNull();
        user.PasswordResetTokenExpiresAt.Should().BeNull();
        user.SecurityStamp.Should().NotBe(originalStamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(user.Id), Times.Once);
    }

    [Fact]
    public async Task ResetPasswordAsync_WithExpiredToken_Fails()
    {
        var user = MakeUser();
        user.PasswordResetToken = "expired-token";
        user.PasswordResetTokenExpiresAt = DateTime.UtcNow.AddMinutes(-5);

        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync([user]);

        var result = await _sut.ResetPasswordAsync("expired-token", "BrandNewPass@1");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid or expired reset link");
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task ResetPasswordAsync_WithUnknownToken_Fails()
    {
        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync([]);

        var result = await _sut.ResetPasswordAsync("no-such-token", "BrandNewPass@1");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid or expired reset link");
    }

    [Fact]
    public async Task ResetPasswordAsync_WithTooShortPassword_Fails()
    {
        var result = await _sut.ResetPasswordAsync("some-token", "short");

        result.Success.Should().BeFalse();
        result.Error.Should().Be("New password must be at least 8 characters");
    }

    [Fact]
    public async Task LogoutAsync_WhenUserNotFound_ReturnsFalse()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _sut.LogoutAsync(99);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeFalse();
        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task LoginAsync_IssuedToken_CarriesSecurityStampClaim()
    {
        // Arrange
        var user = MakeUser();

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.LoginAsync(MakeLoginDTO());

        // Assert — the stamp claim is what OnTokenValidated checks per request.
        var jwt = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler()
            .ReadJwtToken(result.Data!.Token);

        jwt.Claims.Should().Contain(c =>
            c.Type == "stamp" && c.Value == user.SecurityStamp);
    }

    // =========================
    // UNLOCK USER
    // =========================

    [Fact]
    public async Task UnlockUserAsync_WhenUserExists_UnlocksAndReturnsTrue()
    {
        // Arrange
        var user = MakeUser(
            failedAttempts: 5,
            lockoutEnd: DateTime.UtcNow.AddMinutes(10));

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.UnlockUserAsync(1);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeTrue();
        user.LockoutEnd.Should().BeNull();
        user.FailedLoginAttempts.Should().Be(0);

        _userRepo.Verify(r =>
            r.Update(
                It.Is<User>(u => u.LockoutEnd == null && u.FailedLoginAttempts == 0),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task UnlockUserAsync_InvalidatesTheCachedUsersList()
    {
        // The admin page refetches the cached list after unlocking; a stale
        // entry kept showing the account as locked.
        var user = MakeUser(failedAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(10));
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        await _sut.UnlockUserAsync(1);

        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
    }

    [Fact]
    public async Task UnlockUserAsync_WhenRedisFails_StillReportsTheUnlock()
    {
        // The unlock is committed before the cache is touched.
        var user = MakeUser(failedAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(10));
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .ThrowsAsync(new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect, "redis is down"));

        var result = await _sut.UnlockUserAsync(1);

        result.Success.Should().BeTrue();
        result.Data.Should().BeTrue();
    }

    [Fact]
    public async Task UnlockUserAsync_WhenUserNotFound_ReturnsFalse()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _sut.UnlockUserAsync(99);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeFalse();

        _userRepo.Verify(r =>
            r.Update(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // REGISTER
    // =========================

    private static RegisterDTO MakeRegisterDTO(
        string? name = "John Doe",
        string email = "john@barbershop.com",
        string password = "password123",
        string phone = "11999999999") => new()
        {
            Name = name,
            Email = email,
            Password = password,
            PhoneNumber = phone,
            DateOfBirth = new DateTime(1990, 1, 1)
        };

    [Fact]
    public async Task RegisterAsync_WithValidDto_ReturnsSuccessWithToken()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync((User?)null);

        _customerRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Customer>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .ReturnsAsync((Customer c, System.Linq.Expressions.Expression<Func<Customer, object>>[] _) => c);

        _userRepo
            .Setup(r => r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => u);

        // Act
        var result = await _sut.RegisterAsync(MakeRegisterDTO());

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        result.Data.Email.Should().Be("john@barbershop.com");
        result.Data.UserRole.Should().Be(UserRoles.Client.ToString());

        // Customer + User must insert via a single SaveChangesAsync, linked
        // through the Customer navigation property. That one call is its own
        // retryable transaction under EnableRetryOnFailure; a second SaveAsync
        // here would mean the two rows can land apart, and the manual
        // transaction that would have covered them is not available — the
        // execution strategy rejects it. See IUnitOfWork.
        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    private void SetupSuccessfulRegistration()
    {
        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync((User?)null);
        _customerRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Customer>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .ReturnsAsync((Customer c, System.Linq.Expressions.Expression<Func<Customer, object>>[] _) => c);
        _userRepo
            .Setup(r => r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => u);
    }

    [Fact]
    public async Task RegisterAsync_InvalidatesTheCachedUsersAndCustomersLists()
    {
        // Registration creates a Customer as well as a User. Only "users" was
        // cleared, so the admin customers list missed every new client until
        // its cache entry expired.
        SetupSuccessfulRegistration();

        var result = await _sut.RegisterAsync(MakeRegisterDTO());

        result.Success.Should().BeTrue();
        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
        _redis.Verify(r => r.InvalidateByPrefixAsync("customers"), Times.Once);
    }

    [Fact]
    public async Task RegisterAsync_WhenRedisFailsAfterTheCommit_StillSucceeds()
    {
        // The account is already saved when the caches are cleared. A Redis
        // outage used to turn that into "Registration failed", and the
        // user's retry into "This email is already registered".
        SetupSuccessfulRegistration();
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .ThrowsAsync(new StackExchange.Redis.RedisConnectionException(
                StackExchange.Redis.ConnectionFailureType.UnableToConnect, "redis is down"));

        var result = await _sut.RegisterAsync(MakeRegisterDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        _uow.Verify(u => u.SaveAsync(), Times.Once);
        // One failure does not stop the other list from being tried.
        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
        _redis.Verify(r => r.InvalidateByPrefixAsync("customers"), Times.Once);
    }

    [Fact]
    public async Task RegisterAsync_WhenEmailAlreadyExists_ReturnsFail()
    {
        // Arrange
        var existing = MakeUser(email: "john@barbershop.com");

        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync(existing);

        // Act
        var result = await _sut.RegisterAsync(MakeRegisterDTO());

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("This email is already registered.");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Theory]
    [InlineData(null, "john@barbershop.com", "pass", "11999", "Name is required.")]
    [InlineData("", "john@barbershop.com", "pass", "11999", "Name is required.")]
    [InlineData("John", null, "pass", "11999", "Email is required.")]
    [InlineData("John", "", "pass", "11999", "Email is required.")]
    [InlineData("John", "john@x.com", null, "11999", "Password is required.")]
    [InlineData("John", "john@x.com", "", "11999", "Password is required.")]
    [InlineData("John", "john@x.com", "pass", null, "Phone number is required.")]
    [InlineData("John", "john@x.com", "pass", "", "Phone number is required.")]
    public async Task RegisterAsync_WithMissingRequiredField_ReturnsFail(
        string? name, string? email, string? password, string? phone, string expectedError)
    {
        // Act
        var result = await _sut.RegisterAsync(new RegisterDTO
        {
            Name = name!,
            Email = email ?? string.Empty,
            Password = password ?? string.Empty,
            PhoneNumber = phone ?? string.Empty
        });

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be(expectedError);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task RegisterAsync_NormalizesEmailToLowercase()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByEmailAsync("john@barbershop.com"))
            .ReturnsAsync((User?)null);

        _customerRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Customer>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .ReturnsAsync((Customer c, System.Linq.Expressions.Expression<Func<Customer, object>>[] _) => c);

        _userRepo
            .Setup(r => r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => u);

        // Act — email in mixed case
        var result = await _sut.RegisterAsync(MakeRegisterDTO(email: "JOHN@BARBERSHOP.COM"));

        // Assert — stored and returned as lowercase
        result.Success.Should().BeTrue();
        result.Data!.Email.Should().Be("john@barbershop.com");
    }

    // =========================
    // GOOGLE LOGIN
    // =========================

    [Fact]
    public async Task GoogleLoginAsync_WhenClientIdNotConfigured_ReturnsFail()
    {
        // Build a service with no Google:ClientId in config
        var configWithoutGoogle = BuildConfig(googleClientId: null);
        var sut = new AuthService(
            _uow.Object,
            new TokenService(configWithoutGoogle),
            NullLogger<AuthService>.Instance,
            configWithoutGoogle,
            _stamps.Object,
            _emailService.Object,
            _redis.Object,
            _google.Object,
            _notifications.Object);

        // Act
        var result = await sut.GoogleLoginAsync(new GoogleLoginDTO { IdToken = "any-token" });

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Google login is not configured");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task GoogleLoginAsync_WithInvalidToken_ReturnsFail()
    {
        // Build a service with a Google:ClientId configured
        var configWithGoogle = BuildConfig(googleClientId: "test-client-id.apps.googleusercontent.com");
        var sut = new AuthService(
            _uow.Object,
            new TokenService(configWithGoogle),
            NullLogger<AuthService>.Instance,
            configWithGoogle,
            _stamps.Object,
            _emailService.Object,
            _redis.Object,
            // The real validator, so the default implementation is shown to
            // reject a malformed token (it fails parsing, before any network).
            new GoogleTokenValidator(),
            _notifications.Object);

        // Act — "bad-token" will cause GoogleJsonWebSignature.ValidateAsync to throw
        var result = await sut.GoogleLoginAsync(new GoogleLoginDTO { IdToken = "bad-token" });

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Invalid Google token");

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // GOOGLE LOGIN — PAST THE TOKEN CHECK
    // =========================
    // Everything below used to be unreachable from a test: the token was
    // checked with the static GoogleJsonWebSignature.ValidateAsync, so no
    // test could get a valid identity past it.

    private void SetupGoogleIdentity(
        string email = "Ana.Lima@Gmail.com", string? name = "Ana Lima", bool verified = true) =>
        _google
            .Setup(g => g.ValidateAsync("google-id-token", GoogleClientId))
            .ReturnsAsync(new GoogleIdentity("google-subject-123", email, verified, name));

    private static GoogleLoginDTO MakeGoogleLoginDTO() => new() { IdToken = "google-id-token" };

    // Captures the Customer and User a first-time sign-in stages.
    private (List<Customer> Customers, List<User> Users) CaptureSignup()
    {
        var customers = new List<Customer>();
        var users = new List<User>();
        _userRepo.Setup(r => r.GetByEmailAsync(It.IsAny<string>())).ReturnsAsync((User?)null);
        _customerRepo
            .Setup(r => r.AddAsync(
                It.IsAny<Customer>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()))
            .Callback((Customer c, System.Linq.Expressions.Expression<Func<Customer, object>>[] _) => customers.Add(c))
            .ReturnsAsync((Customer c, System.Linq.Expressions.Expression<Func<Customer, object>>[] _) => c);
        _userRepo
            .Setup(r => r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .Callback((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => users.Add(u))
            .ReturnsAsync((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => u);
        return (customers, users);
    }

    [Fact]
    public async Task GoogleLoginAsync_ChecksTheTokenAgainstTheConfiguredClientId()
    {
        // The audience is what stops a token minted for some other Google app
        // from signing in here.
        SetupGoogleIdentity();
        CaptureSignup();

        await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        _google.Verify(g => g.ValidateAsync("google-id-token", GoogleClientId), Times.Once);
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_CreatesAClientAndTheirCustomerProfileInOneSave()
    {
        SetupGoogleIdentity();
        var (customers, users) = CaptureSignup();

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        result.Data.Email.Should().Be("ana.lima@gmail.com");
        result.Data.UserRole.Should().Be(UserRoles.Client.ToString());

        var customer = customers.Should().ContainSingle().Subject;
        customer.Name.Should().Be("Ana Lima");
        customer.Email.Should().Be("ana.lima@gmail.com");

        var user = users.Should().ContainSingle().Subject;
        user.Email.Should().Be("ana.lima@gmail.com");
        user.GoogleId.Should().Be("google-subject-123");
        user.UserRole.Should().Be(UserRoles.Client);
        user.IsActive.Should().BeTrue();
        // No password: such an account signs in only with Google.
        user.PasswordHash.Should().BeEmpty();
        // Linked by navigation property, so both rows go in one SaveChanges —
        // the only atomic write EnableRetryOnFailure allows. A manual
        // transaction here is what once broke every first-time sign-in.
        user.Customer.Should().BeSameAs(customer);
        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_WithoutAName_NamesTheCustomerAfterTheEmail()
    {
        SetupGoogleIdentity(name: null);
        var (customers, _) = CaptureSignup();

        await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        customers.Should().ContainSingle().Which.Name.Should().Be("ana.lima");
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_InvalidatesTheCachedUsersAndCustomersLists()
    {
        SetupGoogleIdentity();
        CaptureSignup();

        await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
        _redis.Verify(r => r.InvalidateByPrefixAsync("customers"), Times.Once);
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_WhenRedisIsDown_StillSignsIn()
    {
        // The account is committed before the caches are touched; reporting
        // "Registration failed" for it would make the retry a returning user
        // whose first attempt "failed".
        SetupGoogleIdentity();
        CaptureSignup();
        SetupRedisDown();

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        _redis.Verify(r => r.InvalidateByPrefixAsync("users"), Times.Once);
        _redis.Verify(r => r.InvalidateByPrefixAsync("customers"), Times.Once);
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_WhenTheSaveFails_ReturnsRegistrationFailed()
    {
        SetupGoogleIdentity();
        CaptureSignup();
        _uow.Setup(u => u.SaveAsync()).ThrowsAsync(new InvalidOperationException("database down"));

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Registration failed. Please try again.");
        _redis.Verify(r => r.InvalidateByPrefixAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GoogleLoginAsync_ReturningGoogleUser_SignsInWithoutWritingAnything()
    {
        SetupGoogleIdentity();
        var user = MakeUser(email: "ana.lima@gmail.com");
        user.GoogleId = "google-subject-123";
        _userRepo.Setup(r => r.GetByEmailAsync("ana.lima@gmail.com")).ReturnsAsync(user);

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        result.Data.Email.Should().Be("ana.lima@gmail.com");
        _customerRepo.Verify(r => r.AddAsync(
            It.IsAny<Customer>(),
            It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()), Times.Never);
        _userRepo.Verify(r => r.AddAsync(
            It.IsAny<User>(),
            It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()), Times.Never);
        _uow.Verify(u => u.SaveAsync(), Times.Never);
        _redis.Verify(r => r.InvalidateByPrefixAsync(It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GoogleLoginAsync_ExistingPasswordAccount_IsLinkedToTheGoogleIdentity()
    {
        // Signed up with a password, now signs in with Google for the first
        // time: the same record, from now on reachable both ways.
        SetupGoogleIdentity();
        var user = MakeUser(email: "ana.lima@gmail.com");
        _userRepo.Setup(r => r.GetByEmailAsync("ana.lima@gmail.com")).ReturnsAsync(user);

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeTrue();
        user.GoogleId.Should().Be("google-subject-123");
        _userRepo.Verify(r => r.Update(
            user,
            It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()), Times.Once);
        _uow.Verify(u => u.SaveAsync(), Times.Once);
        _customerRepo.Verify(r => r.AddAsync(
            It.IsAny<Customer>(),
            It.IsAny<System.Linq.Expressions.Expression<Func<Customer, object>>[]>()), Times.Never);
    }

    [Fact]
    public async Task GoogleLoginAsync_ReturningInactiveUser_IsRefused()
    {
        SetupGoogleIdentity();
        var user = MakeUser(email: "ana.lima@gmail.com", isActive: false);
        user.GoogleId = "google-subject-123";
        _userRepo.Setup(r => r.GetByEmailAsync("ana.lima@gmail.com")).ReturnsAsync(user);

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Account is inactive");
    }

    [Fact]
    public async Task GoogleLoginAsync_WithAnUnverifiedEmail_IsRefusedBeforeAnyLookup()
    {
        // An unverified address could be anyone's; matching it to an
        // existing account would hand that account over.
        SetupGoogleIdentity(verified: false);

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeFalse();
        result.Error.Should().Be("Google account email is not verified");
        _userRepo.Verify(r => r.GetByEmailAsync(It.IsAny<string>()), Times.Never);
    }

    // =========================
    // CHANGE EVENTS FOR OPEN ADMIN PAGES
    // =========================
    // UsersService and CustomersService publish UsersChanged /
    // CustomersChanged on every write, and the admin pages refetch on them.
    // Signup and unlock write those rows from AuthService instead, and
    // published nothing, so a page already open never showed the change.

    private void SetupSignalRDown() =>
        _notifications.Setup(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("hub unavailable"));

    // The order the cache and the hubs were touched in.
    private List<string> RecordCacheAndEventOrder()
    {
        var calls = new List<string>();
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .Callback((string prefix) => calls.Add($"invalidate {prefix}"))
            .Returns(Task.CompletedTask);
        _notifications.Setup(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Callback((string channel, string eventName) => calls.Add($"publish {channel} {eventName}"))
            .Returns(Task.CompletedTask);
        return calls;
    }

    [Fact]
    public async Task RegisterAsync_TellsOpenAdminPagesThatUsersAndCustomersChanged_AfterClearingTheirCaches()
    {
        // After, not before: the event makes the page refetch, and a refetch
        // that beats the invalidation is served the stale cached list.
        SetupSuccessfulRegistration();
        var calls = RecordCacheAndEventOrder();

        var result = await _sut.RegisterAsync(MakeRegisterDTO());

        result.Success.Should().BeTrue();
        calls.Should().Equal(
            "invalidate users",
            "invalidate customers",
            "publish users UsersChanged",
            "publish customers CustomersChanged");
    }

    [Fact]
    public async Task RegisterAsync_WhenSignalRFails_StillSucceeds()
    {
        // The account is committed by then; a hub hiccup must not report it
        // as a failed registration.
        SetupSuccessfulRegistration();
        SetupSignalRDown();

        var result = await _sut.RegisterAsync(MakeRegisterDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
        // One failure does not stop the other event from being tried.
        _notifications.Verify(n => n.PublishAsync("users", "UsersChanged"), Times.Once);
        _notifications.Verify(n => n.PublishAsync("customers", "CustomersChanged"), Times.Once);
    }

    [Fact]
    public async Task RegisterAsync_WhenTheEmailIsTaken_PublishesNothing()
    {
        _userRepo.Setup(r => r.GetByEmailAsync("john@barbershop.com")).ReturnsAsync(MakeUser());

        await _sut.RegisterAsync(MakeRegisterDTO());

        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_TellsOpenAdminPagesThatUsersAndCustomersChanged()
    {
        SetupGoogleIdentity();
        CaptureSignup();
        var calls = RecordCacheAndEventOrder();

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeTrue();
        calls.Should().Equal(
            "invalidate users",
            "invalidate customers",
            "publish users UsersChanged",
            "publish customers CustomersChanged");
    }

    [Fact]
    public async Task GoogleLoginAsync_FirstTimeSignIn_WhenSignalRFails_StillSignsIn()
    {
        SetupGoogleIdentity();
        CaptureSignup();
        SetupSignalRDown();

        var result = await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        result.Success.Should().BeTrue();
        result.Data!.Token.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task GoogleLoginAsync_ReturningUser_PublishesNothing()
    {
        // Nothing an admin page lists has changed.
        SetupGoogleIdentity();
        var user = MakeUser(email: "ana.lima@gmail.com");
        user.GoogleId = "google-subject-123";
        _userRepo.Setup(r => r.GetByEmailAsync("ana.lima@gmail.com")).ReturnsAsync(user);

        await _sut.GoogleLoginAsync(MakeGoogleLoginDTO());

        _notifications.Verify(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Fact]
    public async Task UnlockUserAsync_TellsOpenAdminPagesThatUsersChanged_AfterClearingTheCache()
    {
        var user = MakeUser(failedAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(10));
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);
        var calls = RecordCacheAndEventOrder();

        await _sut.UnlockUserAsync(1);

        calls.Should().Equal("invalidate users", "publish users UsersChanged");
    }

    [Fact]
    public async Task UnlockUserAsync_WhenSignalRFails_StillReportsTheUnlock()
    {
        var user = MakeUser(failedAttempts: 5, lockoutEnd: DateTime.UtcNow.AddMinutes(10));
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);
        SetupSignalRDown();

        var result = await _sut.UnlockUserAsync(1);

        result.Success.Should().BeTrue();
        result.Data.Should().BeTrue();
    }
}
