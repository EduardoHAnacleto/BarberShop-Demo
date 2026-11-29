using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BarberShop.Infrastructure.Migrations
{
    /// <summary>
    /// A date of birth that was never given is NULL, not 0001-01-01: Customer
    /// defaulted to DateTime.MinValue and the worker column could not hold
    /// NULL, so both were listed as born in year 1. Mirrors the block of the
    /// same purpose in database/schema.sql, which is what the Docker stack
    /// runs.
    /// </summary>
    public partial class WorkerDateOfBirthOptional : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<DateTime>(
                name: "WorkerDateOfBirth",
                table: "Workers",
                type: "datetime2",
                nullable: true,
                oldClrType: typeof(DateTime),
                oldType: "datetime2");

            migrationBuilder.Sql(
                "UPDATE [Workers] SET [WorkerDateOfBirth] = NULL WHERE [WorkerDateOfBirth] = '0001-01-01';");
            migrationBuilder.Sql(
                "UPDATE [Customers] SET [CustomerDateOfBirth] = NULL WHERE [CustomerDateOfBirth] = '0001-01-01';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The column cannot go back to NOT NULL while any row is NULL.
            // Customers keep their NULLs: that column was nullable already.
            migrationBuilder.Sql(
                "UPDATE [Workers] SET [WorkerDateOfBirth] = '0001-01-01' WHERE [WorkerDateOfBirth] IS NULL;");

            migrationBuilder.AlterColumn<DateTime>(
                name: "WorkerDateOfBirth",
                table: "Workers",
                type: "datetime2",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified),
                oldClrType: typeof(DateTime),
                oldType: "datetime2",
                oldNullable: true);
        }
    }
}
