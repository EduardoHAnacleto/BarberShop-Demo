using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Models;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Moq;

namespace BarberShop.Tests.Services;

public class AppointmentAccessServiceTests
{
    // =========================
    // SETUP
    // =========================
    private readonly Mock<IUnitOfWork> _uow;
    private readonly Mock<IUserRepository> _userRepo;
    private readonly Mock<IAppointmentRepository> _appointmentRepo;
    private readonly ManualTimeProvider _time = new();
    private readonly BookingTokenService _bookingTokens;
    private readonly AppointmentAccessService _sut;

    public AppointmentAccessServiceTests()
    {
        _userRepo = new Mock<IUserRepository>();
        _appointmentRepo = new Mock<IAppointmentRepository>();

        _uow = new Mock<IUnitOfWork>();
        _uow.Setup(u => u.Users).Returns(_userRepo.Object);
        _uow.Setup(u => u.Appointments).Returns(_appointmentRepo.Object);

        // The real token service, so the booking rules below are checked
        // against real tokens: valid, expired, tampered, someone else's.
        _bookingTokens = TestBookingTokens.Create(_time);

        _sut = new AppointmentAccessService(_uow.Object, _bookingTokens);
    }

    private void VerifyNoUserWasLookedUp() =>
        _userRepo.Verify(r => r.GetByIdAsync(
            It.IsAny<int>(),
            It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);

    // User 10 is the client linked to customer 1; user 20 is the worker
    // linked to worker 5.
    private void SetupClient(int userId = 10, int customerId = 1) =>
        _userRepo
            .Setup(r => r.GetByIdAsync(
                userId,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(new User { Id = userId, CustomerId = customerId, Email = "c@b.com" });

    private void SetupWorker(int userId = 20, int workerId = 5) =>
        _userRepo
            .Setup(r => r.GetByIdAsync(
                userId,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(new User { Id = userId, WorkerId = workerId, Email = "w@b.com" });

    private void SetupAppointment(int id, int customerId, int workerId) =>
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                id,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(new Appointment { Id = id, CustomerId = customerId, WorkerId = workerId });

    // =========================
    // ADMIN — ALWAYS ALLOWED
    // =========================

    [Fact]
    public async Task Admin_CanViewAnyCustomer()
    {
        (await _sut.CanViewCustomerAsync(999, isAdmin: true, customerId: 1))
            .Should().BeTrue();
        // Admin path must not even need a DB lookup.
        _userRepo.Verify(r => r.GetByIdAsync(
            It.IsAny<int>(),
            It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()),
            Times.Never);
    }

    [Fact]
    public async Task Admin_CanChangeTheStatusOfAnyAppointment()
        => (await _sut.CanChangeStatusAsync(999, isAdmin: true, appointmentId: 50))
            .Should().BeTrue();

    // =========================
    // CHANGE STATUS — ASSIGNED WORKER ONLY
    // =========================

    [Fact]
    public async Task AssignedWorker_CanChangeStatus()
    {
        SetupWorker(20, workerId: 5);
        SetupAppointment(50, customerId: 1, workerId: 5);

        (await _sut.CanChangeStatusAsync(20, isAdmin: false, appointmentId: 50))
            .Should().BeTrue();
    }

    [Fact]
    public async Task AnotherWorker_CannotChangeStatus()
    {
        SetupWorker(20, workerId: 5);
        SetupAppointment(50, customerId: 1, workerId: 6);

        (await _sut.CanChangeStatusAsync(20, isAdmin: false, appointmentId: 50))
            .Should().BeFalse();
    }

    [Fact]
    public async Task OwningCustomer_CannotChangeStatus()
    {
        // Owning the booking lets a client reschedule or cancel it
        // (CanMutateAsync), not mark it Completed.
        SetupClient(10, customerId: 1);
        SetupAppointment(50, customerId: 1, workerId: 5);

        (await _sut.CanMutateAsync(10, isAdmin: false, new[] { 50 })).Should().BeTrue();
        (await _sut.CanChangeStatusAsync(10, isAdmin: false, appointmentId: 50))
            .Should().BeFalse();
    }

    [Fact]
    public async Task UnknownUser_CannotChangeStatus()
        => (await _sut.CanChangeStatusAsync(404, isAdmin: false, appointmentId: 50))
            .Should().BeFalse();

    [Fact]
    public async Task Admin_CanViewAnyWorker()
        => (await _sut.CanViewWorkerAsync(999, isAdmin: true, workerId: 5))
            .Should().BeTrue();

    [Fact]
    public async Task Admin_CanMutateAnyAppointment()
        => (await _sut.CanMutateAsync(999, isAdmin: true, new[] { 1, 2, 3 }))
            .Should().BeTrue();

    // =========================
    // CLIENT — OWN CUSTOMER ONLY
    // =========================

    [Fact]
    public async Task Client_CanViewOwnCustomer()
    {
        SetupClient(10, customerId: 1);

        (await _sut.CanViewCustomerAsync(10, isAdmin: false, customerId: 1))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Client_CannotViewAnotherCustomer()
    {
        SetupClient(10, customerId: 1);

        (await _sut.CanViewCustomerAsync(10, isAdmin: false, customerId: 2))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Client_CannotViewWorkerAppointments()
    {
        SetupClient(10, customerId: 1);

        // A client has no linked workerId, so worker views are denied.
        (await _sut.CanViewWorkerAsync(10, isAdmin: false, workerId: 5))
            .Should().BeFalse();
    }

    // =========================
    // WORKER — OWN WORKER ONLY
    // =========================

    [Fact]
    public async Task Worker_CanViewOwnWorker()
    {
        SetupWorker(20, workerId: 5);

        (await _sut.CanViewWorkerAsync(20, isAdmin: false, workerId: 5))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Worker_CannotViewAnotherWorker()
    {
        SetupWorker(20, workerId: 5);

        (await _sut.CanViewWorkerAsync(20, isAdmin: false, workerId: 6))
            .Should().BeFalse();
    }

    // =========================
    // MUTATION — OWNERSHIP
    // =========================

    [Fact]
    public async Task Client_CanMutateOwnAppointment()
    {
        SetupClient(10, customerId: 1);
        SetupAppointment(50, customerId: 1, workerId: 5);

        (await _sut.CanMutateAsync(10, isAdmin: false, new[] { 50 }))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Client_CannotMutateAnotherCustomersAppointment()
    {
        SetupClient(10, customerId: 1);
        SetupAppointment(50, customerId: 2, workerId: 5);

        (await _sut.CanMutateAsync(10, isAdmin: false, new[] { 50 }))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Worker_CanMutateAppointmentAssignedToThem()
    {
        SetupWorker(20, workerId: 5);
        SetupAppointment(50, customerId: 1, workerId: 5);

        (await _sut.CanMutateAsync(20, isAdmin: false, new[] { 50 }))
            .Should().BeTrue();
    }

    [Fact]
    public async Task Mutation_DeniedWhenAnyAppointmentInBatchIsNotOwned()
    {
        SetupClient(10, customerId: 1);
        SetupAppointment(50, customerId: 1, workerId: 5); // owned
        SetupAppointment(51, customerId: 2, workerId: 5); // not owned

        (await _sut.CanMutateAsync(10, isAdmin: false, new[] { 50, 51 }))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Mutation_DeniedWhenAppointmentMissing()
    {
        SetupClient(10, customerId: 1);
        _appointmentRepo
            .Setup(r => r.GetByIdAsync(
                99,
                It.IsAny<System.Linq.Expressions.Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync((Appointment?)null);

        (await _sut.CanMutateAsync(10, isAdmin: false, new[] { 99 }))
            .Should().BeFalse();
    }

    // =========================
    // IS STAFF
    // =========================
    // Staff is an admin, or a user linked to a worker: there is no Worker
    // role, so a barber is known by their user record, not their claims.

    [Fact]
    public async Task IsStaff_AnAdmin_IsStaffWithoutALookup()
    {
        (await _sut.IsStaffAsync(999, isAdmin: true)).Should().BeTrue();
        VerifyNoUserWasLookedUp();
    }

    [Fact]
    public async Task IsStaff_AUserLinkedToAWorker_IsStaff()
    {
        SetupWorker(20, workerId: 5);

        (await _sut.IsStaffAsync(20, isAdmin: false)).Should().BeTrue();
    }

    [Fact]
    public async Task IsStaff_AClient_IsNotStaff()
    {
        SetupClient(10, customerId: 1);

        (await _sut.IsStaffAsync(10, isAdmin: false)).Should().BeFalse();
    }

    [Fact]
    public async Task IsStaff_AnAnonymousCaller_IsNotStaffAndNobodyIsLookedUp()
    {
        (await _sut.IsStaffAsync(null, isAdmin: false)).Should().BeFalse();
        VerifyNoUserWasLookedUp();
    }

    [Fact]
    public async Task IsStaff_AUserWhoIsNotThereAnyMore_IsNotStaff()
        => (await _sut.IsStaffAsync(77, isAdmin: false)).Should().BeFalse();

    // =========================
    // CAN BOOK FOR CUSTOMER
    // =========================
    // Both booking endpoints are anonymous. Before this check they booked
    // for whatever CustomerId the body named — someone else's record, whose
    // reminder emails then went to them — and the response gave back that
    // customer's name, so names could be read off by trying ids.

    [Fact]
    public async Task CanBook_AnAdmin_ForAnyCustomer_WithoutAToken()
    {
        (await _sut.CanBookForCustomerAsync(1, isAdmin: true, customerId: 8, bookingToken: null))
            .Should().BeTrue();
        VerifyNoUserWasLookedUp();
    }

    [Fact]
    public async Task CanBook_AWorker_ForAnyCustomer_WithoutAToken()
    {
        SetupWorker(20, workerId: 5);

        (await _sut.CanBookForCustomerAsync(20, isAdmin: false, customerId: 8, bookingToken: null))
            .Should().BeTrue();
    }

    [Fact]
    public async Task CanBook_StaffWithAnotherCustomersToken_StillMayBook()
    {
        // The token is not what admits staff, so a wrong one does not refuse
        // them either.
        SetupWorker(20, workerId: 5);
        var otherToken = _bookingTokens.Issue(9);

        (await _sut.CanBookForCustomerAsync(20, isAdmin: false, customerId: 8, otherToken))
            .Should().BeTrue();
    }

    [Fact]
    public async Task CanBook_AClient_ForTheirOwnLinkedCustomer_WithoutAToken()
    {
        SetupClient(10, customerId: 1);

        (await _sut.CanBookForCustomerAsync(10, isAdmin: false, customerId: 1, bookingToken: null))
            .Should().BeTrue();
    }

    [Fact]
    public async Task CanBook_AClient_ForSomeoneElse_WithoutAToken_IsRefused()
    {
        SetupClient(10, customerId: 1);

        (await _sut.CanBookForCustomerAsync(10, isAdmin: false, customerId: 2, bookingToken: null))
            .Should().BeFalse();
    }

    [Fact]
    public async Task CanBook_AClient_ForACustomerTheyJustCreated_WithItsToken()
    {
        SetupClient(10, customerId: 1);

        (await _sut.CanBookForCustomerAsync(10, isAdmin: false, customerId: 2, _bookingTokens.Issue(2)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task CanBook_ASignedInUserWithNoCustomer_NeedsTheToken()
    {
        // The /book flow for a signed-in account with no customer linked: it
        // creates one first, and books for it with the token it was given.
        _userRepo
            .Setup(r => r.GetByIdAsync(
                30,
                It.IsAny<System.Linq.Expressions.Expression<Func<User, object>>[]>()))
            .ReturnsAsync(new User { Id = 30, Email = "new@b.com" });

        (await _sut.CanBookForCustomerAsync(30, isAdmin: false, customerId: 2, bookingToken: null))
            .Should().BeFalse();
        (await _sut.CanBookForCustomerAsync(30, isAdmin: false, customerId: 2, _bookingTokens.Issue(2)))
            .Should().BeTrue();
    }

    [Fact]
    public async Task CanBook_Anonymously_WithAValidTokenForThatCustomer()
    {
        (await _sut.CanBookForCustomerAsync(null, isAdmin: false, customerId: 2, _bookingTokens.Issue(2)))
            .Should().BeTrue();
        VerifyNoUserWasLookedUp();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    public async Task CanBook_Anonymously_WithoutAToken_IsRefused(string? token)
    {
        (await _sut.CanBookForCustomerAsync(null, isAdmin: false, customerId: 2, token))
            .Should().BeFalse();
    }

    [Fact]
    public async Task CanBook_Anonymously_WithTheTokenForAnotherCustomer_IsRefused()
    {
        // The attack: create a customer of your own, and use its token to
        // book for — and read the name of — customer 2.
        var mine = _bookingTokens.Issue(3);

        (await _sut.CanBookForCustomerAsync(null, isAdmin: false, customerId: 2, mine))
            .Should().BeFalse();
    }

    [Fact]
    public async Task CanBook_Anonymously_WithAnExpiredToken_IsRefused()
    {
        var token = _bookingTokens.Issue(2);

        _time.Advance(BookingTokenService.Lifetime + TimeSpan.FromSeconds(1));

        (await _sut.CanBookForCustomerAsync(null, isAdmin: false, customerId: 2, token))
            .Should().BeFalse();
    }

    [Fact]
    public async Task CanBook_Anonymously_WithATamperedToken_IsRefused()
    {
        var fields = _bookingTokens.Issue(3).Split('.');
        var forged = $"2.{fields[1]}.{fields[2]}";

        (await _sut.CanBookForCustomerAsync(null, isAdmin: false, customerId: 2, forged))
            .Should().BeFalse();
    }
}
