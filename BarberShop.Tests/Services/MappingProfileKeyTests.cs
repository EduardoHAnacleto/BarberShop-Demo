using AutoMapper;
using BarberShop.Application.DTOs;
using BarberShop.Application.Services;
using BarberShop.Domain.Models;
using FluentAssertions;

namespace BarberShop.Tests.Services;

/// <summary>
/// Every Update in the service layer does `_mapper.Map(dto, entity)` against
/// an entity EF is already tracking, and the route — not the body — carries
/// the id. So a DTO with an Id that AutoMapper is allowed to copy writes 0
/// over the primary key, and EF aborts the save with "The property 'X.Id' is
/// part of a key and so cannot be modified". The global handler turns that
/// into a bare 409 with no field named, which is why editing a service looked
/// like a conflict rather than a mapping defect.
///
/// Worker, User and WorkingHours each carried their own Ignore and comment;
/// Service, Customer, Appointment, BusinessSchedule and WorkerSchedule did
/// not, so editing any of those was impossible. This covers the whole profile
/// at once rather than waiting for the next one to be missed.
/// </summary>
public class MappingProfileKeyTests
{
    private static IMapper Mapper() =>
        new MapperConfiguration(cfg => cfg.AddProfile<MappingProfile>(),
            NullLoggerFactory.Instance).CreateMapper();

    private static class NullLoggerFactory
    {
        public static Microsoft.Extensions.Logging.ILoggerFactory Instance { get; } =
            Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance;
    }

    // No AssertConfigurationIsValid() here on purpose. The profile has unmapped
    // destination members across several maps and always has; turning that into
    // a failing test would either block this fix behind unrelated cleanup or
    // push someone into silencing it. These tests assert the one property that
    // actually broke writes — the key.

    [Fact]
    public void MappingServiceDto_LeavesTheTrackedKeyAlone()
    {
        var existing = new Service { Id = 42, Name = "Old", Description = "d", Duration = 20, Price = 25m };
        var dto = new ServiceDTO { Name = "New", Description = "d2", Duration = 30, Price = 99.99m };

        Mapper().Map(dto, existing);

        existing.Id.Should().Be(42, "the route id is authoritative");
        existing.Price.Should().Be(99.99m, "the editable fields must still be applied");
        existing.Name.Should().Be("New");
    }

    [Fact]
    public void MappingCustomerDto_LeavesTheTrackedKeyAlone()
    {
        var existing = new Customer { Id = 7, Name = "Old" };
        var dto = new CustomerDTO { Name = "New" };

        Mapper().Map(dto, existing);

        existing.Id.Should().Be(7);
        existing.Name.Should().Be("New");
    }

    [Fact]
    public void MappingBusinessScheduleDto_LeavesTheTrackedKeyAlone()
    {
        var existing = new BusinessSchedule { Id = 3, IsOpen = false };
        var dto = new BusinessScheduleDTO { IsOpen = true };

        Mapper().Map(dto, existing);

        existing.Id.Should().Be(3);
        existing.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void MappingWorkerScheduleDto_LeavesTheTrackedKeyAlone()
    {
        var existing = new WorkerSchedule { Id = 11, IsOpen = false };
        var dto = new WorkerScheduleDTO { IsOpen = true };

        Mapper().Map(dto, existing);

        existing.Id.Should().Be(11);
        existing.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void MappingAppointmentDto_LeavesTheTrackedKeyAlone()
    {
        var existing = new Appointment { Id = 99, WorkerId = 1, CustomerId = 1, ServiceId = 1 };
        var dto = new AppointmentRequestDTO { WorkerId = 2, CustomerId = 3, ServiceId = 4 };

        Mapper().Map(dto, existing);

        existing.Id.Should().Be(99);
        existing.WorkerId.Should().Be(2);
    }
}
