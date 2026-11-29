using BarberShop.Infrastructure.Migrations;
using FluentAssertions;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace BarberShop.Tests.Database;

/// <summary>
/// The migration that added Appointments.AppointmentServicePrice gave the
/// column a default of 0 and nothing else, and reports sum that column, so
/// applying it to a live database zeroed every past booking's revenue.
/// UpOperations is what `dotnet ef database update` executes, in order.
/// </summary>
public class AppointmentPriceMigrationTests
{
    private static IReadOnlyList<MigrationOperation> Up() =>
        new AppointmentPriceAndBookingUniqueness().UpOperations;

    [Fact]
    public void ExistingBookings_ArePricedFromTheServiceList_AfterTheColumnIsAdded()
    {
        var operations = Up().ToList();

        var addColumn = operations.FindIndex(o =>
            o is AddColumnOperation { Table: "Appointments", Name: "AppointmentServicePrice" });
        addColumn.Should().BeGreaterThanOrEqualTo(0);

        var backfill = operations.FindIndex(o =>
            o is SqlOperation sql && sql.Sql.Contains("[AppointmentServicePrice]"));
        backfill.Should().BeGreaterThan(addColumn, "the backfill can only run once the column exists");

        var statement = string.Join(" ",
            ((SqlOperation)operations[backfill]).Sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        statement.Should().Contain("UPDATE a SET a.[AppointmentServicePrice] = s.[ServicePrice]")
            .And.Contain("FROM [Appointments] a")
            .And.Contain("INNER JOIN [Services] s ON s.[ServiceId] = a.[AppointmentServiceId]");
    }
}
