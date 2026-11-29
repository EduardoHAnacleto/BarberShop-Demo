using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace BarberShop.Infrastructure.Data;

/// <summary>
/// Builds an AppDbContext for the EF Core command-line tools.
///
/// Without this, `dotnet ef migrations add` fails with "no database provider
/// has been configured". The tools boot the API's host to find the context,
/// and they do it as Development — where Program.cs deliberately registers
/// UseInMemoryDatabase, a provider that has no migrator. So the command could
/// not run at all, which is why the repository has a single migration from the
/// day it was created while the schema has moved on in database/schema.sql.
///
/// Migrations are generated from the model, not from a database, so the
/// connection string here never has to point at anything that exists. It is
/// read from the environment all the same, so that a command that does need a
/// live database — `dotnet ef database update`, `dotnet ef dbcontext script` —
/// can be given one:
///
///   $env:ConnectionStrings__DefaultConnection = "Server=localhost,1433;..."
///   dotnet ef migrations add Something --project BarberShop.Infrastructure `
///       --startup-project BarberShop.API
///
/// Note that the deployed stack does not run migrations: the schema comes from
/// database/schema.sql and the compose seed, and this context's model has to be
/// kept in step with them by hand. Migrations exist here so that the model's
/// history is legible and so a change can be diffed, not as the deployment
/// mechanism.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    private const string Placeholder =
        "Server=localhost,1433;Database=barbershop;User Id=sa;Password=design-time-only;TrustServerCertificate=True;";

    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString =
            Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")
            ?? Placeholder;

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        return new AppDbContext(options);
    }
}
