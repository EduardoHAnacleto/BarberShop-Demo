using BarberShop.API.Controllers;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Enums;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using System.Security.Claims;

namespace BarberShop.Tests.Controllers;

public class CustomersControllerTests
{
    private readonly Mock<ICustomersService> _customers;
    private readonly Mock<IUsersService> _users;
    private readonly Mock<ILoyaltyService> _loyalty;
    private readonly Mock<IAppointmentAccessService> _access;
    private readonly BookingTokenService _bookingTokens;
    private readonly CustomersController _sut;

    public CustomersControllerTests()
    {
        _customers = new Mock<ICustomersService>();
        _users = new Mock<IUsersService>();
        _loyalty = new Mock<ILoyaltyService>();
        _access = new Mock<IAppointmentAccessService>();
        _bookingTokens = TestBookingTokens.Create();
        _sut = new CustomersController(
            _customers.Object, _users.Object, _loyalty.Object, _access.Object, _bookingTokens);
    }

    private void SetCaller(int userId, string? role = null)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, userId.ToString()) };
        if (role is not null)
            claims.Add(new Claim(ClaimTypes.Role, role));

        var identity = new ClaimsIdentity(claims, "TestAuth");
        _sut.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) },
        };
    }

    private void SetAnonymousCaller() =>
        _sut.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

    // =========================
    // GET /api/customers/me
    // =========================

    [Fact]
    public async Task GetMe_ResolvesOwnCustomerFromJwt()
    {
        // Arrange — user 6 is linked to customer 1.
        SetCaller(6);
        _users.Setup(u => u.GetByIdAsync(6))
            .ReturnsAsync(new UserResponseDTO { Id = 6, CustomerId = 1, UserRole = UserRoles.Client });
        _customers.Setup(c => c.GetByIdAsync(1))
            .ReturnsAsync(new CustomerDTO { Id = 1, Name = "Emily" });

        // Act
        var result = await _sut.GetMe();

        // Assert
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().BeOfType<CustomerDTO>().Which.Id.Should().Be(1);
        // Must never read a customer id supplied by the caller — only their own.
        _customers.Verify(c => c.GetByIdAsync(1), Times.Once);
    }

    [Fact]
    public async Task GetMe_WhenNoLinkedCustomer_ReturnsNotFound()
    {
        SetCaller(9);
        _users.Setup(u => u.GetByIdAsync(9))
            .ReturnsAsync(new UserResponseDTO { Id = 9, CustomerId = null, UserRole = UserRoles.User });

        var result = await _sut.GetMe();

        result.Should().BeOfType<NotFoundResult>();
        _customers.Verify(c => c.GetByIdAsync(It.IsAny<int>()), Times.Never);
    }

    // =========================
    // GET /api/customers/me/loyalty
    // =========================

    [Fact]
    public async Task GetMyLoyalty_ResolvesOwnCustomerFromJwt()
    {
        SetCaller(6);
        _users.Setup(u => u.GetByIdAsync(6))
            .ReturnsAsync(new UserResponseDTO { Id = 6, CustomerId = 1 });
        _loyalty.Setup(l => l.GetStatusAsync(1))
            .ReturnsAsync(new LoyaltyStatusDTO { CompletedVisits = 3, VisitsForReward = 10, VisitsUntilReward = 7 });

        var result = await _sut.GetMyLoyalty();

        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        ok.Value.Should().BeOfType<LoyaltyStatusDTO>().Which.CompletedVisits.Should().Be(3);
        _loyalty.Verify(l => l.GetStatusAsync(1), Times.Once);
    }

    [Fact]
    public async Task GetMyLoyalty_WhenNoLinkedCustomer_ReturnsNotFound()
    {
        SetCaller(9);
        _users.Setup(u => u.GetByIdAsync(9))
            .ReturnsAsync(new UserResponseDTO { Id = 9, CustomerId = null });

        var result = await _sut.GetMyLoyalty();

        result.Should().BeOfType<NotFoundResult>();
        _loyalty.Verify(l => l.GetStatusAsync(It.IsAny<int>()), Times.Never);
    }

    // =========================
    // PUT /api/customers/me
    // =========================

    [Fact]
    public async Task UpdateMe_UpdatesTheCallersOwnCustomerRecord()
    {
        // Arrange — caller 6 → customer 1; the route id cannot be spoofed.
        SetCaller(6);
        _users.Setup(u => u.GetByIdAsync(6))
            .ReturnsAsync(new UserResponseDTO { Id = 6, CustomerId = 1 });
        _customers.Setup(c => c.Update(1, It.IsAny<CustomerDTO>()))
            .ReturnsAsync(Result<CustomerDTO>.Ok(new CustomerDTO { Id = 1, Name = "Emily R." }));

        // Act
        var result = await _sut.UpdateMe(new CustomerDTO { Id = 999, Name = "Emily R." });

        // Assert — the caller's own id (1) is used, not the DTO's spoofed 999.
        result.Should().BeOfType<OkObjectResult>();
        _customers.Verify(c => c.Update(1, It.IsAny<CustomerDTO>()), Times.Once);
        _customers.Verify(c => c.Update(999, It.IsAny<CustomerDTO>()), Times.Never);
    }

    // =========================
    // POST /api/customers — THE BOOKING TOKEN
    // =========================
    // The /book flow creates the visitor's customer here and then books for
    // it. The booking endpoints only book for a customer on the caller's own
    // account or with this token, so it is what lets a visitor book for the
    // customer they entered and for no one else.

    private const int NewCustomerId = 31;

    private void CreatingSucceeds() =>
        _customers.Setup(c => c.Create(It.IsAny<CustomerDTO>()))
            .ReturnsAsync(Result<CustomerDTO>.Ok(new CustomerDTO
            {
                Id = NewCustomerId,
                Name = "Emily Johnson",
                Email = "emily@example.com",
                PhoneNumber = "021 555 0101",
            }));

    private void CallerIsStaff(bool staff) =>
        _access.Setup(a => a.IsStaffAsync(It.IsAny<int?>(), It.IsAny<bool>())).ReturnsAsync(staff);

    private static CreatedCustomerDTO Created(IActionResult result) =>
        result.Should().BeOfType<CreatedAtActionResult>()
            .Which.Value.Should().BeOfType<CreatedCustomerDTO>().Subject;

    [Fact]
    public async Task Create_Anonymously_ReturnsATokenThatBooksForTheNewCustomerOnly()
    {
        SetAnonymousCaller();
        CreatingSucceeds();
        CallerIsStaff(false);

        var created = Created(await _sut.Create(new CustomerDTO { Name = "Emily Johnson" }));

        created.Id.Should().Be(NewCustomerId);
        created.Name.Should().Be("Emily Johnson");
        _bookingTokens.IsValidFor(created.BookingToken, NewCustomerId).Should().BeTrue();
        _bookingTokens.IsValidFor(created.BookingToken, NewCustomerId + 1).Should().BeFalse();
        _access.Verify(a => a.IsStaffAsync(null, false), Times.Once);
    }

    [Fact]
    public async Task Create_ByASignedInUserWhoIsNotStaff_ReturnsAToken()
    {
        // A signed-in account with no customer linked books through /book
        // the same way, so it needs the token as much as a visitor does.
        SetCaller(9, "User");
        CreatingSucceeds();
        CallerIsStaff(false);

        var created = Created(await _sut.Create(new CustomerDTO { Name = "Emily Johnson" }));

        _bookingTokens.IsValidFor(created.BookingToken, NewCustomerId).Should().BeTrue();
        _access.Verify(a => a.IsStaffAsync(9, false), Times.Once);
    }

    [Theory]
    [InlineData("Admin", true)]
    [InlineData("User", false)]
    public async Task Create_ByStaff_ReturnsNoToken(string role, bool isAdmin)
    {
        // An admin, or a worker (a user linked to a worker record): staff
        // book for anyone, so a token would only be one more thing to leak.
        SetCaller(1, role);
        CreatingSucceeds();
        CallerIsStaff(true);

        var created = Created(await _sut.Create(new CustomerDTO { Name = "Emily Johnson" }));

        created.BookingToken.Should().BeNull();
        _access.Verify(a => a.IsStaffAsync(1, isAdmin), Times.Once);
    }

    [Fact]
    public async Task Create_WhenTheServiceRefuses_ReturnsBadRequestAndNoToken()
    {
        SetAnonymousCaller();
        _customers.Setup(c => c.Create(It.IsAny<CustomerDTO>()))
            .ReturnsAsync(Result<CustomerDTO>.Fail("Invalid Name"));

        var result = await _sut.Create(new CustomerDTO { Name = " " });

        result.Should().BeOfType<BadRequestObjectResult>();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Create_ResponseJson_HasTheCustomerAndABookingTokenField(bool staff)
    {
        // The shape the frontend reads: the customer's own fields, camelCase
        // as the API writes them, and bookingToken — null for staff.
        SetAnonymousCaller();
        CreatingSucceeds();
        CallerIsStaff(staff);

        var created = Created(await _sut.Create(new CustomerDTO { Name = "Emily Johnson" }));
        var json = System.Text.Json.JsonSerializer.SerializeToElement<object>(created,
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
            });

        json.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["id", "name", "dateOfBirth", "email", "phoneNumber", "bookingToken"]);
        json.GetProperty("id").GetInt32().Should().Be(NewCustomerId);

        var token = json.GetProperty("bookingToken");
        if (staff)
            token.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        else
            _bookingTokens.IsValidFor(token.GetString(), NewCustomerId).Should().BeTrue();
    }

    [Fact]
    public void CreatedCustomerDTO_From_CarriesEveryCustomerField()
    {
        // From copies the fields by hand; a field added to CustomerDTO later
        // and not to From would silently drop out of the create response.
        var customer = new CustomerDTO
        {
            Id = 5,
            Name = "Emily Johnson",
            DateOfBirth = new DateTime(1990, 4, 2),
            Email = "emily@example.com",
            PhoneNumber = "021 555 0101",
        };
        foreach (var property in typeof(CustomerDTO).GetProperties())
            property.GetValue(customer).Should().NotBeNull(
                $"set {property.Name} above, so this test checks it is copied");

        var created = CreatedCustomerDTO.From(customer, "token");

        created.Should().BeEquivalentTo(customer);
        created.BookingToken.Should().Be("token");
    }
}
