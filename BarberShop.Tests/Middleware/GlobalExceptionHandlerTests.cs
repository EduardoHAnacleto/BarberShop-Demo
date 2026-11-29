using BarberShop.API.Middleware;
using BarberShop.Application.Common;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace BarberShop.Tests.Middleware;

public class GlobalExceptionHandlerTests
{
    private static async Task<(int Status, string Error)> HandleAsync(Exception exception)
    {
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();

        var handled = await new GlobalExceptionHandler(NullLogger<GlobalExceptionHandler>.Instance)
            .TryHandleAsync(context, exception, CancellationToken.None);

        handled.Should().BeTrue();

        context.Response.Body.Position = 0;
        using var body = await JsonDocument.ParseAsync(context.Response.Body);
        return (context.Response.StatusCode, body.RootElement.GetProperty("error").GetString()!);
    }

    [Fact]
    public async Task ConcurrencyConflict_Is409_WithAMessageThatSaysToRetry()
    {
        // What UnitOfWork.SaveAsync throws when SQL Server refuses a write
        // because another request won — Update, ChangeStatus and
        // DelayAppointments let it propagate, and it used to come back 500.
        var (status, error) = await HandleAsync(
            new ConcurrencyConflictException("lost a race", new Exception("2601")));

        status.Should().Be(StatusCodes.Status409Conflict);
        error.Should().Contain("Someone else changed this").And.Contain("try again");
    }

    [Fact]
    public async Task ALockThatCouldNotBeTaken_IsThe409Too()
    {
        // What UnitOfWork.RunLockedAsync throws when a booking waited out the
        // worker's lock. The booking path lets it through rather than calling
        // the slot taken, so this is the answer the client gets.
        var (status, error) = await HandleAsync(
            new ConcurrencyConflictException("lock timed out") { LockNotAcquired = true });

        status.Should().Be(StatusCodes.Status409Conflict);
        error.Should().Contain("try again");
    }

    [Fact]
    public async Task InvalidOperation_IsStill409_WithTheGenericMessage()
    {
        var (status, error) = await HandleAsync(new InvalidOperationException("boom"));

        status.Should().Be(StatusCodes.Status409Conflict);
        error.Should().Be("The request conflicts with the current state of the resource");
    }

    [Fact]
    public async Task AnythingElse_IsStill500()
    {
        var (status, error) = await HandleAsync(new Exception("boom"));

        status.Should().Be(StatusCodes.Status500InternalServerError);
        error.Should().Be("An unexpected error occurred");
    }
}
