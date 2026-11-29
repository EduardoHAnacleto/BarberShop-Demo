using AutoMapper;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text.Json;

namespace BarberShop.Tests.Services;

public class UsersServiceTests
{
    // =========================
    // SETUP
    // =========================
    private readonly Mock<IUnitOfWork> _uow;
    private readonly Mock<IUserRepository> _userRepo;
    private readonly Mock<IRedisService> _redis;
    private readonly Mock<INotificationPublisher> _notifications;
    private readonly Mock<ISecurityStampService> _stamps;
    private readonly IMapper _mapper;
    private readonly UsersService _sut;

    public UsersServiceTests()
    {
        _userRepo = new Mock<IUserRepository>();
        _uow = new Mock<IUnitOfWork>();
        _uow.Setup(u => u.Users).Returns(_userRepo.Object);
        _uow.Setup(u => u.SaveAsync()).ReturnsAsync(1);

        _redis = new Mock<IRedisService>();
        _redis.Setup(r => r.GetAsync<List<UserResponseDTO>>(It.IsAny<string>()))
            .ReturnsAsync((List<UserResponseDTO>?)null);
        _redis.Setup(r => r.GetAsync<UserResponseDTO>(It.IsAny<string>()))
            .ReturnsAsync((UserResponseDTO?)null);
        _redis.Setup(r => r.SetAsync(It.IsAny<string>(), It.IsAny<List<UserResponseDTO>>(), It.IsAny<TimeSpan?>()))
            .Returns(Task.CompletedTask);
        _redis.Setup(r => r.SetAsync(It.IsAny<string>(), It.IsAny<UserResponseDTO>(), It.IsAny<TimeSpan?>()))
            .Returns(Task.CompletedTask);
        _redis.Setup(r => r.InvalidateByPrefixAsync(It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _notifications = new Mock<INotificationPublisher>();
        _notifications.Setup(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Returns(Task.CompletedTask);

        _mapper = new MapperConfiguration(cfg =>
        {
            cfg.AddProfile<MappingProfile>();
        }, NullLoggerFactory.Instance).CreateMapper();

        _stamps = new Mock<ISecurityStampService>();
        _stamps.Setup(s => s.InvalidateCacheAsync(It.IsAny<int>()))
            .Returns(Task.CompletedTask);

        _sut = new UsersService(_uow.Object, _mapper, _redis.Object, _notifications.Object, NullLogger<UsersService>.Instance, _stamps.Object);
    }

    // =========================
    // HELPERS
    // =========================
    private static User MakeUser(int id = 1, string email = "john@barbershop.com") => new()
    {
        Id = id,
        Email = email,
        PasswordHash = BCrypt.Net.BCrypt.HashPassword("password123"),
        UserRole = UserRoles.Client,
        IsActive = true,
        CreatedAt = DateTime.UtcNow
    };

    private static UserRequestDTO MakeUserRequestDTO(string email = "john@barbershop.com") => new()
    {
        Email = email,
        PasswordHash = "password123",
        UserRole = UserRoles.Client,
        IsActive = true
    };

    // =========================
    // GET ALL
    // =========================

    [Fact]
    public async Task GetAllAsync_WhenUsersExist_ReturnsMappedDtoList()
    {
        // Arrange
        var users = new List<User>
        {
            MakeUser(1, "john@barbershop.com"),
            MakeUser(2, "jane@barbershop.com")
        };

        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(users);

        // Act
        var result = await _sut.GetAllAsync();

        // Assert
        result.Should().HaveCount(2);
        result[0].Email.Should().Be("john@barbershop.com");
        result[1].Email.Should().Be("jane@barbershop.com");
    }

    [Fact]
    public async Task GetAllAsync_WhenNoUsersExist_ReturnsEmptyList()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync([]);

        // Act
        var result = await _sut.GetAllAsync();

        // Assert
        result.Should().NotBeNull();
        result.Should().BeEmpty();
    }

    // =========================
    // GET BY ID
    // =========================

    [Fact]
    public async Task GetByIdAsync_WhenUserExists_ReturnsMappedDto()
    {
        // Arrange
        var user = MakeUser(1);

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.GetByIdAsync(1);

        // Assert
        result.Should().NotBeNull();
        result!.Id.Should().Be(1);
        result.Email.Should().Be("john@barbershop.com");
        result.UserRole.Should().Be(UserRoles.Client);
        result.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task GetByIdAsync_WhenUserNotFound_ReturnsNull()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _sut.GetByIdAsync(99);

        // Assert
        result.Should().BeNull();
    }

    // =========================
    // CREATE
    // =========================

    [Fact]
    public async Task Create_WithValidDto_ReturnsSuccessWithMappedDto()
    {
        // Arrange
        var dto = MakeUserRequestDTO();

        // Simula que não existe usuário com esse email
        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync([]);

        _userRepo
            .Setup(r => r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User u,
                System.Linq.Expressions.Expression<Func<User, object>>[] _) => u);

        // Act
        var result = await _sut.Create(dto);

        // Assert
        result.Success.Should().BeTrue();
        result.Error.Should().BeNull();
        result.Data.Should().NotBeNull();
        result.Data!.Email.Should().Be("john@barbershop.com");
        result.Data.UserRole.Should().Be(UserRoles.Client);

        _userRepo.Verify(r =>
            r.AddAsync(
                It.Is<User>(u => u.Email == "john@barbershop.com"),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task Create_WithDuplicateEmail_ReturnsFail()
    {
        // Arrange
        var dto = MakeUserRequestDTO();
        var existing = new List<User> { MakeUser(1) };

        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(existing);

        // Act
        var result = await _sut.Create(dto);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be("Email already exists");
        result.Data.Should().BeNull();

        _userRepo.Verify(r =>
            r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Theory]
    [InlineData("", "Invalid Email")]
    [InlineData("  ", "Invalid Email")]
    [InlineData(null, "Invalid Email")]
    public async Task Create_WithInvalidEmail_ReturnsFail(string? email, string expectedError)
    {
        // Arrange
        var dto = MakeUserRequestDTO(email!);

        // Act
        var result = await _sut.Create(dto);

        // Assert
        result.Success.Should().BeFalse();
        result.Error.Should().Be(expectedError);

        _userRepo.Verify(r =>
            r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // UPDATE
    // =========================

    [Fact]
    public async Task Update_WhenUserExists_ReturnsSuccessWithUpdatedData()
    {
        // Arrange
        var existing = MakeUser(1);

        var dto = MakeUserRequestDTO("updated@barbershop.com");
        dto.UserRole = UserRoles.Admin;

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(existing);

        // Act
        var result = await _sut.Update(1, dto);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().NotBeNull();
        result.Data!.Email.Should().Be("updated@barbershop.com");
        result.Data.UserRole.Should().Be(UserRoles.Admin);

        _userRepo.Verify(r =>
            r.Update(
                It.Is<User>(u => u.Email == "updated@barbershop.com"),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task Update_WhenEmailChanges_RotatesSecurityStamp()
    {
        // Arrange
        var existing = MakeUser(1, "old@barbershop.com");
        var originalStamp = existing.SecurityStamp;

        var dto = MakeUserRequestDTO("new@barbershop.com");
        dto.PasswordHash = ""; // keep current password

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(existing);

        // Act
        await _sut.Update(1, dto);

        // Assert — email change must revoke previously issued tokens.
        existing.SecurityStamp.Should().NotBe(originalStamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(1), Times.Once);
    }

    [Fact]
    public async Task Update_WhenPasswordProvided_RotatesSecurityStampAndRehashes()
    {
        // Arrange
        var existing = MakeUser(1);
        var originalStamp = existing.SecurityStamp;
        var originalHash = existing.PasswordHash;

        var dto = MakeUserRequestDTO(existing.Email);
        dto.PasswordHash = "NewPassword@123";

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(existing);

        // Act
        await _sut.Update(1, dto);

        // Assert
        existing.SecurityStamp.Should().NotBe(originalStamp);
        existing.PasswordHash.Should().NotBe(originalHash);
        BCrypt.Net.BCrypt.Verify("NewPassword@123", existing.PasswordHash).Should().BeTrue();
        _stamps.Verify(s => s.InvalidateCacheAsync(1), Times.Once);
    }

    [Fact]
    public async Task Update_WhenCredentialsUnchangedAndStillActive_KeepsStampAndPassword()
    {
        // Arrange — same email, empty password means "keep current password",
        // and the account stays active.
        //
        // This test used to edit IsActive to false as its "non-credential
        // field", and so pinned that deactivating an account kept its
        // sessions. It must not: see Update_WhenDeactivating_RotatesTheStamp.
        // The rule it is here for still holds for an account left active.
        var existing = MakeUser(1);
        var originalStamp = existing.SecurityStamp;
        var originalHash = existing.PasswordHash;

        var dto = MakeUserRequestDTO(existing.Email);
        dto.PasswordHash = "";
        dto.IsActive = true;
        dto.CustomerId = 7; // a non-credential field being edited

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(existing);

        // Act
        await _sut.Update(1, dto);

        // Assert — sessions survive edits that do not touch credentials, and
        // the stored hash must not be replaced by a hash of the empty string.
        existing.SecurityStamp.Should().Be(originalStamp);
        existing.PasswordHash.Should().Be(originalHash);
        existing.CustomerId.Should().Be(7);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    // =========================
    // UPDATE — DEACTIVATION ENDS SESSIONS
    // =========================
    // A deactivated user's tokens could keep working from a stamp cached
    // around the commit, and reactivating the account made every one of them
    // valid again, because nothing rotated the stamp. Deactivating now
    // rotates it and, after the commit, invalidates the stamp cache; a
    // reactivation leaves the new stamp in place, so the old tokens stay
    // dead. The race itself is in Database/UserSessionRevocationTests.

    private void SetupUser(User user) =>
        _userRepo
            .Setup(r => r.GetByIdAsync(
                user.Id,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

    // The order of the save and the cache invalidation, as they happen.
    private List<string> RecordSaveAndInvalidation()
    {
        var calls = new List<string>();
        _uow.Setup(u => u.SaveAsync()).Callback(() => calls.Add("save")).ReturnsAsync(1);
        _stamps.Setup(s => s.InvalidateCacheAsync(It.IsAny<int>()))
            .Callback<int>(id => calls.Add($"invalidate {id}"))
            .Returns(Task.CompletedTask);
        return calls;
    }

    private static UserRequestDTO KeepCredentials(User user, bool isActive)
    {
        var dto = MakeUserRequestDTO(user.Email);
        dto.PasswordHash = "";
        dto.IsActive = isActive;
        return dto;
    }

    [Fact]
    public async Task Update_WhenDeactivating_RotatesTheStamp()
    {
        var existing = MakeUser(1);
        var originalStamp = existing.SecurityStamp;
        var originalHash = existing.PasswordHash;
        SetupUser(existing);
        var calls = RecordSaveAndInvalidation();

        await _sut.Update(1, KeepCredentials(existing, isActive: false));

        existing.IsActive.Should().BeFalse();
        existing.SecurityStamp.Should().NotBe(originalStamp);
        existing.PasswordHash.Should().Be(originalHash);
        // Invalidated after the commit, never before: a check that read the
        // version ahead of the commit could cache the old stamp under the
        // new one (see SecurityStampService.InvalidateCacheAsync).
        calls.Should().Equal("save", "invalidate 1");
    }

    [Fact]
    public async Task Update_WhenReactivating_KeepsTheStampDeactivationGaveIt()
    {
        // The tokens from before the deactivation carry the stamp it
        // replaced, so leaving this one alone keeps them dead; the user
        // signs in again and gets a token with this stamp.
        var existing = MakeUser(1);
        existing.IsActive = false;
        var stampAfterDeactivation = existing.SecurityStamp;
        SetupUser(existing);

        await _sut.Update(1, KeepCredentials(existing, isActive: true));

        existing.IsActive.Should().BeTrue();
        existing.SecurityStamp.Should().Be(stampAfterDeactivation);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Update_OfAnAccountThatStaysInactive_KeepsTheStamp()
    {
        // Already revoked when it was deactivated; an edit to it now has no
        // tokens left to end.
        var existing = MakeUser(1);
        existing.IsActive = false;
        var stamp = existing.SecurityStamp;
        SetupUser(existing);

        await _sut.Update(1, KeepCredentials(existing, isActive: false));

        existing.SecurityStamp.Should().Be(stamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    // =========================
    // UPDATE — A ROLE CHANGE ENDS SESSIONS
    // =========================
    // The role is a claim in the token, and the Admin checks read the claim,
    // not the row. Changing UserRole did not rotate the stamp, so a demoted
    // admin kept the Admin role in every token they held until they logged
    // out or it expired (up to 30 days). Any change of role now rotates it
    // and, after the commit, invalidates the stamp cache. The token itself
    // is in Database/UserSessionRevocationTests.

    [Theory]
    [InlineData(UserRoles.Admin, UserRoles.Client)]
    [InlineData(UserRoles.Admin, UserRoles.User)]
    [InlineData(UserRoles.User, UserRoles.Client)]
    [InlineData(UserRoles.Client, UserRoles.Admin)]
    [InlineData(UserRoles.Client, UserRoles.User)]
    public async Task Update_WhenTheRoleChanges_RotatesTheStamp(UserRoles from, UserRoles to)
    {
        var existing = MakeUser(1);
        existing.UserRole = from;
        var originalStamp = existing.SecurityStamp;
        var originalHash = existing.PasswordHash;
        SetupUser(existing);
        var calls = RecordSaveAndInvalidation();

        var dto = KeepCredentials(existing, isActive: true);
        dto.UserRole = to;
        await _sut.Update(1, dto);

        existing.UserRole.Should().Be(to);
        existing.SecurityStamp.Should().NotBe(originalStamp);
        existing.PasswordHash.Should().Be(originalHash);
        calls.Should().Equal("save", "invalidate 1");
    }

    [Fact]
    public async Task Update_WhenTheRoleStaysTheSame_KeepsTheStamp()
    {
        var existing = MakeUser(1);
        existing.UserRole = UserRoles.Admin;
        var stamp = existing.SecurityStamp;
        SetupUser(existing);

        var dto = KeepCredentials(existing, isActive: true);
        dto.UserRole = UserRoles.Admin;
        await _sut.Update(1, dto);

        existing.SecurityStamp.Should().Be(stamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    [Theory]
    [InlineData(null, 5, null, null)]  // linked to a barber
    [InlineData(5, null, null, null)]  // the barber link removed
    [InlineData(5, null, 6, null)]     // moved to another barber
    [InlineData(null, null, null, 7)]  // linked to a customer
    [InlineData(null, 7, null, null)]  // the customer link removed
    public async Task Update_WhenOnlyTheLinkedRecordsChange_KeepsTheStamp(
        int? workerBefore, int? customerBefore, int? workerAfter, int? customerAfter)
    {
        // Not in the token: every check reads the links from the row on each
        // request, so the next one already acts on the new link. Signing the
        // user out would protect nothing.
        var existing = MakeUser(1);
        existing.WorkerId = workerBefore;
        existing.CustomerId = customerBefore;
        var stamp = existing.SecurityStamp;
        SetupUser(existing);

        var dto = KeepCredentials(existing, isActive: true);
        dto.WorkerId = workerAfter;
        dto.CustomerId = customerAfter;
        await _sut.Update(1, dto);

        existing.WorkerId.Should().Be(workerAfter);
        existing.CustomerId.Should().Be(customerAfter);
        existing.SecurityStamp.Should().Be(stamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    // =========================
    // AN OMITTED isActive
    // =========================
    // UserRequestDTO.IsActive was a bool that defaulted to true, so a PUT
    // that left isActive out reactivated an account an admin had switched
    // off. Omitted is now null, which an update reads as "unchanged" and a
    // create as "active". These build the DTO from the JSON body, as the API
    // does, so "omitted" is what a client really sends.

    private static UserRequestDTO FromJson(string json) =>
        JsonSerializer.Deserialize<UserRequestDTO>(
            json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

    private const string BodyWithoutIsActive =
        """{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0 }""";

    private static string BodyWithIsActive(bool isActive) =>
        $$"""{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": {{(isActive ? "true" : "false")}} }""";

    [Fact]
    public async Task Update_WhenIsActiveIsOmitted_KeepsAnInactiveAccountInactive()
    {
        var existing = MakeUser(1);
        existing.IsActive = false;
        SetupUser(existing);

        await _sut.Update(1, FromJson(BodyWithoutIsActive));

        existing.IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Update_WhenIsActiveIsOmitted_KeepsAnActiveAccountActive()
    {
        // Not read as false either: that would switch the account off, and
        // end its sessions, on an edit that never mentioned it.
        var existing = MakeUser(1);
        var stamp = existing.SecurityStamp;
        SetupUser(existing);

        await _sut.Update(1, FromJson(BodyWithoutIsActive));

        existing.IsActive.Should().BeTrue();
        existing.SecurityStamp.Should().Be(stamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Update_WhenIsActiveIsGiven_AppliesIt(bool before, bool after)
    {
        var existing = MakeUser(1);
        existing.IsActive = before;
        SetupUser(existing);

        await _sut.Update(1, FromJson(BodyWithIsActive(after)));

        existing.IsActive.Should().Be(after);
    }

    // Every user Create adds, as it hands them to the repository.
    private List<User> RecordAddedUsers()
    {
        var added = new List<User>();
        _userRepo
            .Setup(r => r.GetAllAsync(
                It.IsAny<System.Linq.Expressions.Expression<Func<User, bool>>>(),
                It.IsAny<Func<IQueryable<User>, IOrderedQueryable<User>>>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync([]);
        _userRepo
            .Setup(r => r.AddAsync(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .Callback((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => added.Add(u))
            .ReturnsAsync((User u, System.Linq.Expressions.Expression<Func<User, object>>[] _) => u);
        return added;
    }

    [Fact]
    public async Task Create_WhenIsActiveIsOmitted_CreatesAnActiveAccount()
    {
        // As create has always done, and as the admin form's blank user is.
        var added = RecordAddedUsers();

        var result = await _sut.Create(FromJson(
            """{ "email": "new@barbershop.com", "passwordHash": "password123", "userRole": 0 }"""));

        result.Success.Should().BeTrue();
        added.Should().ContainSingle().Which.IsActive.Should().BeTrue();
        result.Data!.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task Create_WhenIsActiveIsFalse_CreatesAnInactiveAccount()
    {
        var added = RecordAddedUsers();

        var result = await _sut.Create(FromJson(
            """{ "email": "new@barbershop.com", "passwordHash": "password123", "userRole": 0, "isActive": false }"""));

        result.Success.Should().BeTrue();
        added.Should().ContainSingle().Which.IsActive.Should().BeFalse();
        result.Data!.IsActive.Should().BeFalse();
    }

    // =========================
    // AN OMITTED userRole
    // =========================
    // UserRequestDTO.UserRole was the plain enum, so a PUT that left it out
    // was read as its default, Client, and demoted whoever it edited. It is
    // now null when omitted: an update keeps the role, a create makes a
    // client.

    [Theory]
    [InlineData(UserRoles.Admin)]
    [InlineData(UserRoles.User)]
    [InlineData(UserRoles.Client)]
    public async Task Update_WhenUserRoleIsOmitted_KeepsTheRoleAndTheSessions(UserRoles role)
    {
        var existing = MakeUser(1);
        existing.UserRole = role;
        var stamp = existing.SecurityStamp;
        SetupUser(existing);

        await _sut.Update(1, FromJson(
            """{ "email": "john@barbershop.com", "passwordHash": "", "isActive": true }"""));

        existing.UserRole.Should().Be(role);
        existing.SecurityStamp.Should().Be(stamp);
        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task Create_WhenUserRoleIsOmitted_CreatesAClient()
    {
        // The least access: a body that forgets the role never makes staff.
        var added = RecordAddedUsers();

        var result = await _sut.Create(FromJson(
            """{ "email": "new@barbershop.com", "passwordHash": "password123" }"""));

        result.Success.Should().BeTrue();
        added.Should().ContainSingle().Which.UserRole.Should().Be(UserRoles.Client);
        result.Data!.UserRole.Should().Be(UserRoles.Client);
    }

    [Fact]
    public async Task Create_WhenUserRoleIsGiven_UsesIt()
    {
        var added = RecordAddedUsers();

        await _sut.Create(FromJson(
            """{ "email": "new@barbershop.com", "passwordHash": "password123", "userRole": 3 }"""));

        added.Should().ContainSingle().Which.UserRole.Should().Be(UserRoles.Admin);
    }

    // =========================
    // CreatedAt IS THE SERVER'S
    // =========================
    // UserRequestDTO carried a CreatedAt that defaulted to now, and the
    // mapping copied it, so every edit — the admin users form never sends
    // it — reset the account's creation date to the moment of the edit.

    private static readonly DateTime MadeLongAgo = new(2024, 03, 01, 9, 30, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("""{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": true }""")]
    [InlineData("""{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": true, "createdAt": "2030-01-01T00:00:00Z" }""")]
    public async Task Update_NeverChangesWhenTheAccountWasCreated(string body)
    {
        var existing = MakeUser(1);
        existing.CreatedAt = MadeLongAgo;
        SetupUser(existing);

        await _sut.Update(1, FromJson(body));

        existing.CreatedAt.Should().Be(MadeLongAgo);
    }

    [Fact]
    public async Task Create_RecordsWhenTheAccountWasCreated_WhateverTheBodySays()
    {
        var added = RecordAddedUsers();

        await _sut.Create(FromJson(
            """{ "email": "new@barbershop.com", "passwordHash": "password123", "createdAt": "2020-01-01T00:00:00Z" }"""));

        added.Should().ContainSingle().Which.CreatedAt
            .Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
    }

    // =========================
    // THE LOCKOUT IS NOT A PUT'S TO CHANGE
    // =========================
    // UserRequestDTO carried LockoutEnd and the mapping copied it, so every
    // edit through the admin users form — which never sends it — cleared the
    // lockout of a locked account, and left the failed-attempt count at five
    // so the next wrong password locked it again. Sign-in sets the lockout
    // and the unlock endpoint lifts it; a PUT now does neither.

    private const string AdminFormEdit =
        """{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": true }""";

    [Theory]
    [InlineData(AdminFormEdit)]
    [InlineData("""{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": true, "lockoutEnd": null }""")]
    [InlineData("""{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": true, "lockoutEnd": "2020-01-01T00:00:00Z" }""")]
    public async Task Update_LeavesALockedAccountLocked(string body)
    {
        var lockedUntil = DateTime.UtcNow.AddMinutes(10);
        var existing = MakeUser(1);
        existing.LockoutEnd = lockedUntil;
        existing.FailedLoginAttempts = 5;
        SetupUser(existing);

        await _sut.Update(1, FromJson(body));

        existing.LockoutEnd.Should().Be(lockedUntil);
        existing.FailedLoginAttempts.Should().Be(5);
    }

    [Fact]
    public async Task Update_CannotLockAnAccount()
    {
        var existing = MakeUser(1);
        SetupUser(existing);

        await _sut.Update(1, FromJson(
            """{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0, "isActive": true, "lockoutEnd": "2099-01-01T00:00:00Z" }"""));

        existing.LockoutEnd.Should().BeNull();
    }

    [Fact]
    public async Task Create_NeverMakesALockedAccount()
    {
        var added = RecordAddedUsers();

        await _sut.Create(FromJson(
            """{ "email": "new@barbershop.com", "passwordHash": "password123", "lockoutEnd": "2099-01-01T00:00:00Z" }"""));

        added.Should().ContainSingle().Which.LockoutEnd.Should().BeNull();
    }

    [Fact]
    public async Task Update_WhenUserNotFound_ReturnsSuccessWithNullData()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _sut.Update(99, MakeUserRequestDTO());

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeNull();

        _userRepo.Verify(r =>
            r.Update(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    // =========================
    // DELETE
    // =========================

    [Fact]
    public async Task Delete_WhenUserExists_ReturnsSuccessAndCallsRepository()
    {
        // Arrange
        var user = MakeUser(1);

        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);

        // Act
        var result = await _sut.Delete(1);

        // Assert
        result.Success.Should().BeTrue();

        _userRepo.Verify(r =>
            r.Delete(
                It.Is<User>(u => u.Id == 1),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Once);

        _uow.Verify(u => u.SaveAsync(), Times.Once);
    }

    [Fact]
    public async Task Delete_WhenUserNotFound_ReturnsSuccessWithNullData()
    {
        // Arrange
        _userRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync((User?)null);

        // Act
        var result = await _sut.Delete(99);

        // Assert
        result.Success.Should().BeTrue();
        result.Data.Should().BeNull();

        _userRepo.Verify(r =>
            r.Delete(
                It.IsAny<User>(),
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);

        _uow.Verify(u => u.SaveAsync(), Times.Never);
    }

    [Fact]
    public async Task Delete_WhenUserHasLinkedRecords_ReturnsFriendlyErrorInsteadOfThrowing()
    {
        // Regression test: a DbUpdateException on delete used to bubble up as a
        // raw 500 — UsersService.Delete must catch it and fail gracefully.
        var user = MakeUser(1);
        _userRepo
            .Setup(r => r.GetByIdAsync(
                1,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(user);
        _uow.Setup(u => u.SaveAsync()).ThrowsAsync(new InvalidOperationException("FK violation"));

        var result = await _sut.Delete(1);

        result.Success.Should().BeFalse();
        result.Error.Should().Contain("linked records");
    }

    // =========================
    // DELETE — ENDS SESSIONS
    // =========================

    [Fact]
    public async Task Delete_WhenUserExists_DropsTheCachedStampAfterTheCommit()
    {
        // The row and its stamp go, but the per-request check reads the
        // cached stamp first, so a copy cached around the commit kept a
        // deleted user's tokens working until it expired.
        SetupUser(MakeUser(1));
        var calls = RecordSaveAndInvalidation();

        await _sut.Delete(1);

        calls.Should().Equal("save", "invalidate 1");
    }

    [Fact]
    public async Task Delete_WhenRefused_LeavesTheSessionsAlone()
    {
        // Not deleted, so still a user, still signed in.
        SetupUser(MakeUser(1));
        _uow.Setup(u => u.SaveAsync()).ThrowsAsync(new InvalidOperationException("FK violation"));

        await _sut.Delete(1);

        _stamps.Verify(s => s.InvalidateCacheAsync(It.IsAny<int>()), Times.Never);
    }
}