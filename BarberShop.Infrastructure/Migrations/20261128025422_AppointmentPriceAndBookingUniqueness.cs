using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberShop.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AppointmentPriceAndBookingUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameIndex(
                name: "IX_Appointments_AppointmentWorkerId",
                table: "Appointments",
                newName: "IX_Appointments_WorkerId");

            migrationBuilder.AddColumn<decimal>(
                name: "AppointmentServicePrice",
                table: "Appointments",
                type: "decimal(10,2)",
                precision: 10,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            // Added by hand; the generator does not write data migrations.
            //
            // The column arrives as 0 on every existing booking, and reports
            // now sum this column instead of the live price list, so without
            // this `dotnet ef database update` would zero the shop's entire
            // revenue history in one step. The current price is the best
            // available estimate of what each past booking was worth — it is
            // what the old reports computed — so nothing moves at the moment
            // of the change; it only stops moving afterwards. database/
            // schema.sql backfills the same way for databases built from it.
            migrationBuilder.Sql(
                """
                UPDATE a
                SET a.[AppointmentServicePrice] = s.[ServicePrice]
                FROM [Appointments] a
                INNER JOIN [Services] s ON s.[ServiceId] = a.[AppointmentServiceId];
                """);

            migrationBuilder.CreateIndex(
                name: "UX_Appointments_Worker_ScheduledFor_Active",
                table: "Appointments",
                columns: new[] { "AppointmentWorkerId", "AppointmentScheduledFor" },
                unique: true,
                filter: "[AppointmentStatus] IN (0, 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_Appointments_Worker_ScheduledFor_Active",
                table: "Appointments");

            migrationBuilder.DropColumn(
                name: "AppointmentServicePrice",
                table: "Appointments");

            migrationBuilder.RenameIndex(
                name: "IX_Appointments_WorkerId",
                table: "Appointments",
                newName: "IX_Appointments_AppointmentWorkerId");
        }
    }
}
