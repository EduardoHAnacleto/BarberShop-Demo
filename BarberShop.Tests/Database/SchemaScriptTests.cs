using FluentAssertions;
using System.Text.RegularExpressions;

namespace BarberShop.Tests.Database;

/// <summary>
/// database/schema.sql is run by sqlcmd in the sqlserver-init container and
/// never by these tests, which have no database to run it against. So these
/// read the script and the compose file instead, the way HubQueryTokenTests
/// reads its sources: the defects they guard are about what the text says —
/// a check that runs before the CREATE, and a flag that makes its failure
/// stop the stack.
///
/// docker-compose.standalone.yml carries its own inline copy of the schema
/// (the recruiter stack needs no files on disk), and that copy had drifted:
/// no AppointmentServicePrice column and no booking key, so the current API
/// failed every appointment query against a database built from it. The
/// schema tests run against both.
/// </summary>
public class SchemaScriptTests
{
    public static TheoryData<string> SchemaScripts => new()
    {
        "database/schema.sql",
        "docker-compose.standalone.yml",
    };

    private const string BookingKeyCreate =
        "CREATE UNIQUE INDEX [UX_Appointments_Worker_ScheduledFor_Active]";

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null &&
               !File.Exists(Path.Combine(dir.FullName, "BarberShop.API", "BarberShop.API.csproj")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the tests must run inside the repository");
        return Path.Combine(dir!.FullName, Path.Combine(parts));
    }

    // Line endings depend on the checkout (core.autocrlf), not on the file.
    private static string Read(params string[] parts) =>
        File.ReadAllText(RepoFile(parts)).Replace("\r\n", "\n");

    // The sqlserver-init service of a compose file, up to the next service.
    private static string InitService(string composeFile)
    {
        var compose = Read(composeFile);
        var init = Regex.Match(compose, @"(?ms)^  sqlserver-init:\n(.*?)(?=^  \S)");
        init.Success.Should().BeTrue($"{composeFile} defines the sqlserver-init service");
        return init.Groups[1].Value;
    }

    [Theory]
    [MemberData(nameof(SchemaScripts))]
    public void BookingKey_IsOnlyCreatedAfterCheckingForExistingDuplicates(string path)
    {
        var script = Read(path.Split('/'));

        var create = script.IndexOf(BookingKeyCreate, StringComparison.Ordinal);
        create.Should().BePositive();

        // The batch that creates the index, from its existence check to GO.
        var batchStart = script.LastIndexOf(
            "IF NOT EXISTS (SELECT * FROM sys.indexes WHERE name = 'UX_Appointments_Worker_ScheduledFor_Active')",
            create, StringComparison.Ordinal);
        batchStart.Should().BePositive();
        var batch = script[batchStart..create];

        // A duplicate check over the same columns and filter as the index...
        batch.Should().MatchRegex(
            @"GROUP BY \[AppointmentWorkerId\], \[AppointmentScheduledFor\]\s+HAVING COUNT\(\*\) > 1");
        batch.Should().Contain("WHERE [AppointmentStatus] IN (0, 1)");

        // ...that fails loudly (severity 16 is an error sqlcmd -b exits on)
        // and does not try to repair the data itself.
        batch.Should().MatchRegex(@"RAISERROR\(N'Cannot create UX_Appointments_Worker_ScheduledFor_Active:[^']*', 16, 1\)");
        batch.Should().NotMatchRegex(@"(?i)\bUPDATE\b|\bDELETE\b");
    }

    [Theory]
    [MemberData(nameof(SchemaScripts))]
    public void Appointments_HaveThePriceColumn_AndExistingBookingsArePricedWhenItIsAdded(string path)
    {
        // The API maps Appointment.ServicePrice, so a table without the
        // column fails every query that touches appointments.
        var script = Read(path.Split('/'));

        var table = Regex.Match(script, @"(?s)CREATE TABLE \[dbo\]\.\[Appointments\] \((.*?)\n\s*\);");
        table.Success.Should().BeTrue();
        table.Groups[1].Value.Should().MatchRegex(@"\[AppointmentServicePrice\]\s+DECIMAL\(10,2\)\s+NOT NULL DEFAULT 0");

        // A database built before the column existed gets it added, and its
        // bookings priced from the current list rather than left at 0 —
        // reports sum this column, so 0 would erase past revenue. Through
        // EXEC, because the batch is compiled before the ALTER has run.
        var add = Regex.Match(script,
            @"ADD \[AppointmentServicePrice\] DECIMAL\(10,2\) NOT NULL\s+CONSTRAINT \[DF_Appointments_ServicePrice\] DEFAULT \(0\);");
        add.Success.Should().BeTrue();
        var backfill = Regex.Match(script,
            @"EXEC\('UPDATE a SET a\.\[AppointmentServicePrice\] = s\.\[ServicePrice\]\s+FROM \[dbo\]\.\[Appointments\] a\s+INNER JOIN \[dbo\]\.\[Services\] s ON s\.\[ServiceId\] = a\.\[AppointmentServiceId\];'\)");
        backfill.Success.Should().BeTrue();
        backfill.Index.Should().BeGreaterThan(add.Index, "the backfill can only run once the column exists");
    }

    [Theory]
    [MemberData(nameof(SchemaScripts))]
    public void DatesOfBirth_NeverGivenAreNull_NotYearOne(string path)
    {
        // Worker.DateOfBirth and Customer.DateOfBirth are nullable: a date of
        // birth that was never given is NULL. The worker column was NOT NULL
        // and Customer defaulted to DateTime.MinValue, so both were stored as
        // 0001-01-01 and the admin listed them as born in year 1.
        var script = Read(path.Split('/'));

        var table = Regex.Match(script, @"(?s)CREATE TABLE \[dbo\]\.\[Workers\] \((.*?)\n\s*\);");
        table.Success.Should().BeTrue();
        table.Groups[1].Value.Should().MatchRegex(@"\[WorkerDateOfBirth\]\s+DATETIME2\s+NULL,");

        // A database built before: the column is relaxed only while it is
        // still NOT NULL, and the year-1 dates are cleared after that.
        var alter = Regex.Match(script,
            @"AND is_nullable = 0\)\s+BEGIN\s+ALTER TABLE \[dbo\]\.\[Workers\] ALTER COLUMN \[WorkerDateOfBirth\] DATETIME2 NULL;");
        alter.Success.Should().BeTrue();
        foreach (var (tableName, column) in new[] { ("Workers", "WorkerDateOfBirth"), ("Customers", "CustomerDateOfBirth") })
        {
            var clear = Regex.Match(script,
                $@"UPDATE \[dbo\]\.\[{tableName}\] SET \[{column}\] = NULL\s+WHERE \[{column}\] = '{{1,2}}0001-01-01'{{1,2}};");
            clear.Success.Should().BeTrue($"{path} clears the year-1 dates of {tableName}");
            clear.Index.Should().BeGreaterThan(alter.Index, "the worker column must hold NULL before it is set to NULL");
        }
    }

    [Theory]
    [MemberData(nameof(SchemaScripts))]
    public void QuotedIdentifier_IsOnBeforeTheFilteredIndexIsCreated(string path)
    {
        // A filtered index cannot be created with QUOTED_IDENTIFIER off,
        // which is how sqlcmd connects unless started with -I.
        var script = Read(path.Split('/'));

        var set = script.IndexOf("SET QUOTED_IDENTIFIER ON;", StringComparison.Ordinal);
        set.Should().BeGreaterThanOrEqualTo(0);
        set.Should().BeLessThan(script.IndexOf(BookingKeyCreate, StringComparison.Ordinal));
    }

    [Fact]
    public void SchemaInit_StopsOnTheFirstError()
    {
        var compose = Read("docker-compose.yml");

        var init = Regex.Match(compose, @"(?ms)^  sqlserver-init:\n(.*?)(?=^  \S)");
        init.Success.Should().BeTrue("docker-compose.yml defines the sqlserver-init service");

        // Without -b sqlcmd reports the error, runs the rest of the script
        // and exits 0, so the api starts against a schema that is missing
        // whatever failed.
        init.Groups[1].Value.Should().Contain("\"/opt/mssql-tools18/bin/sqlcmd\"")
            .And.Contain("\"-b\"");
    }

    [Fact]
    public void StandaloneSchemaInit_StopsOnTheFirstError()
    {
        // Same failure as above, twice over: neither sqlcmd call had -b, and
        // the bash script around them would have carried on regardless.
        var init = InitService("docker-compose.standalone.yml");

        init.Should().MatchRegex(@"(?m)^\s+- \|\n\s+set -e\n", "the script stops at the first failing command");
        var calls = Regex.Matches(init, @"(?m)^\s*/opt/mssql-tools18/bin/sqlcmd .*$");
        calls.Should().NotBeEmpty();
        calls.Should().AllSatisfy(call => call.Value.Should().Contain(" -b "));
    }

    [Fact]
    public void StandaloneSchemaInit_SqlContainsNoDoubleQuote()
    {
        // Each -Q argument is one double-quoted bash string. A double quote
        // in the SQL would end it early and hand the rest to bash as shell
        // commands, so every argument must run from -Q " to a closing quote
        // that ends its line.
        var init = InitService("docker-compose.standalone.yml");

        var opened = Regex.Matches(init, "-Q \"").Count;
        var queries = Regex.Matches(init, "-Q \"(?<sql>[^\"]*)\"(?<rest>[^\n]*)\n");

        opened.Should().BeGreaterThan(0);
        queries.Should().HaveCount(opened);
        queries.Should().AllSatisfy(q => q.Groups["rest"].Value.Trim().Should().BeEmpty());
        // And the schema really is inside one of them, not after a quote.
        queries.Should().Contain(q => q.Groups["sql"].Value.Contains(BookingKeyCreate));
    }

    [Fact]
    public void StandaloneSeed_TheAdminSignsInWithTheDocumentedPassword()
    {
        // The SQL reaches sqlcmd through two rounds of expansion: compose
        // turns $$ into $, then bash, reading the -Q argument in double
        // quotes, expands a $ followed by a digit as a positional parameter,
        // which is empty. The hash used to be written $2a$$11$$92IX..., so
        // the row was stored as "a12IX...", not a BCrypt hash at all, and
        // signing in as the admin threw inside BCrypt and answered 500.
        var init = InitService("docker-compose.standalone.yml");
        var sql = Regex.Matches(init, "-Q \"(?<sql>[^\"]*)\"")
            .Select(m => m.Groups["sql"].Value)
            .Single(s => s.Contains("'admin@barbershop.com'"));

        var afterCompose = sql.Replace("$$", "$");
        afterCompose.Should().NotMatchRegex(@"(?<!\\)\$",
            "bash would expand every $ that is not escaped with a backslash");
        var afterBash = afterCompose.Replace("\\$", "$");

        var hash = Regex.Match(afterBash, @"VALUES \('admin@barbershop\.com', '(?<hash>[^']*)'").Groups["hash"].Value;
        BCrypt.Net.BCrypt.Verify("Admin@123", hash).Should().BeTrue(
            "README and RECRUITER_SETUP give Admin@123 as the admin password");
    }
}
