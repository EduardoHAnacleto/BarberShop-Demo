using AutoMapper;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using BarberShop.Application.Services;
using BarberShop.Domain.Models;
using BarberShop.Tests.Helpers;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Linq.Expressions;

namespace BarberShop.Tests.Services;

/// <summary>
/// Cached lists that show another entity's data — the appointments list's
/// customer, worker and service names, the reviews' names, the workers'
/// services — must be refreshed by that entity's writes, not only by their
/// own. Each write used to invalidate only its own prefix, so a rename went
/// on showing the old name for up to ten minutes.
/// </summary>
public class EmbeddedDataInvalidationTests
{
    private readonly InMemoryRedisService _redis = new();
    private readonly List<(string Channel, string EventName)> _published = [];
    private readonly Mock<INotificationPublisher> _notifications = new();
    private readonly Mock<IUnitOfWork> _uow = new();
    private readonly IMapper _mapper = new MapperConfiguration(
        cfg => cfg.AddProfile<MappingProfile>(), NullLoggerFactory.Instance).CreateMapper();

    public EmbeddedDataInvalidationTests()
    {
        _notifications.Setup(n => n.PublishAsync(It.IsAny<string>(), It.IsAny<string>()))
            .Callback((string channel, string eventName) => _published.Add((channel, eventName)))
            .Returns(Task.CompletedTask);
        _uow.Setup(u => u.SaveAsync()).ReturnsAsync(1);
    }

    // BaseService's InvalidateAndNotifyAsync, under any prefix.
    private sealed class Writer(IRedisService redis, INotificationPublisher notifications)
        : BaseService(redis, notifications, NullLogger.Instance)
    {
        public Task WroteAsync(string prefix, string eventName) => InvalidateAndNotifyAsync(prefix, eventName);
    }

    // =========================
    // WHICH PREFIXES
    // =========================
    [Theory]
    [InlineData("customers", "CustomersChanged", new[] { "appointments", "reviews" })]
    [InlineData("workers", "WorkersChanged", new[] { "appointments", "reviews" })]
    [InlineData("services", "ServicesChanged", new[] { "appointments", "reviews", "workers" })]
    public async Task AWrite_InvalidatesAndAnnouncesEveryListThatShowsItsData(
        string prefix, string eventName, string[] shownIn)
    {
        await new Writer(_redis, _notifications.Object).WroteAsync(prefix, eventName);

        foreach (var other in shownIn.Append(prefix))
            (await _redis.GetPrefixVersionAsync(other)).Should().Be(1, $"{other} shows {prefix} data");

        var events = new Dictionary<string, string>
        {
            ["appointments"] = "AppointmentsChanged",
            ["reviews"] = "ReviewsChanged",
            ["workers"] = "WorkersChanged",
            [prefix] = eventName,
        };
        _published.Should().BeEquivalentTo(shownIn.Append(prefix).Select(p => (p, events[p])));
    }

    [Theory]
    [InlineData("appointments", "AppointmentsChanged")]
    [InlineData("reviews", "ReviewsChanged")]
    [InlineData("users", "UsersChanged")]
    public async Task AWrite_ToDataNoOtherListShows_TouchesOnlyItsOwnPrefix(string prefix, string eventName)
    {
        await new Writer(_redis, _notifications.Object).WroteAsync(prefix, eventName);

        _published.Should().Equal((prefix, eventName));
        foreach (var other in new[] { "appointments", "reviews", "workers", "customers", "services", "users" }.Except([prefix]))
            (await _redis.GetPrefixVersionAsync(other)).Should().Be(0);
    }

    // =========================
    // THE SYMPTOM
    // =========================
    [Fact]
    public async Task RenamingACustomer_ShowsTheNewNameInTheCachedAppointmentsList()
    {
        var customer = new Customer { Id = 1, Name = "Jane Doe" };
        var appointments = new Mock<IAppointmentRepository>();
        appointments
            .Setup(r => r.GetAllAsync(
                It.IsAny<Expression<Func<Appointment, bool>>?>(),
                It.IsAny<Func<IQueryable<Appointment>, IOrderedQueryable<Appointment>>?>(),
                It.IsAny<Expression<Func<Appointment, object>>[]>()))
            .ReturnsAsync(() =>
            [
                new Appointment
                {
                    Id = 1, CustomerId = 1, Customer = customer,
                    WorkerId = 1, Worker = new Worker { Id = 1, Name = "John Barber" },
                    ServiceId = 1, Service = new Service { Id = 1, Name = "Haircut" },
                },
            ]);
        var customers = new Mock<ICustomerRepository>();
        customers.Setup(r => r.GetByIdAsync(1, It.IsAny<Expression<Func<Customer, object>>[]>()))
            .ReturnsAsync(customer);
        _uow.Setup(u => u.Appointments).Returns(appointments.Object);
        _uow.Setup(u => u.Customers).Returns(customers.Object);

        var appointmentsService = new AppointmentsService(
            _uow.Object, _mapper, _redis, _notifications.Object, NullLogger<AppointmentsService>.Instance,
            new Mock<IWaitlistService>().Object, new Mock<IShopClock>().Object);
        var customersService = new CustomersService(
            _uow.Object, _mapper, _redis, _notifications.Object, NullLogger<CustomersService>.Instance);

        (await appointmentsService.GetAllAsync()).Single().CustomerName.Should().Be("Jane Doe");

        await customersService.Update(1, new CustomerDTO { Name = "Jane Smith", Email = "jane@example.com" });

        (await appointmentsService.GetAllAsync()).Single().CustomerName.Should().Be("Jane Smith");
        _published.Should().Contain(("appointments", "AppointmentsChanged"));
    }

    [Fact]
    public async Task RepricingAService_ShowsTheNewPriceInTheCachedWorkersList()
    {
        var service = new Service { Id = 2, Name = "Haircut", Duration = 30, Price = 35 };
        var workers = new Mock<IWorkerRepository>();
        workers
            .Setup(r => r.GetAllAsync(
                It.IsAny<Expression<Func<Worker, bool>>?>(),
                It.IsAny<Func<IQueryable<Worker>, IOrderedQueryable<Worker>>?>(),
                It.IsAny<Expression<Func<Worker, object>>[]>()))
            .ReturnsAsync(() => [new Worker { Id = 1, Name = "John Barber", ProvidedServices = [service] }]);
        var services = new Mock<IServiceRepository>();
        services.Setup(r => r.GetByIdAsync(2, It.IsAny<Expression<Func<Service, object>>[]>()))
            .ReturnsAsync(service);
        _uow.Setup(u => u.Workers).Returns(workers.Object);
        _uow.Setup(u => u.Services).Returns(services.Object);

        var workersService = new WorkersService(
            _uow.Object, _mapper, _redis, _notifications.Object, NullLogger<WorkersService>.Instance);
        var servicesService = new ServicesService(
            _uow.Object, _mapper, _redis, _notifications.Object, NullLogger<ServicesService>.Instance);

        (await workersService.GetAllAsync()).Single().ProvidedServices.Single().Price.Should().Be(35);

        await servicesService.Update(2, new ServiceDTO { Name = "Haircut", Duration = 30, Price = 40 });

        (await workersService.GetAllAsync()).Single().ProvidedServices.Single().Price.Should().Be(40);
        _published.Should().Contain(("workers", "WorkersChanged"));
    }
}
