using BarberShop.Application.Common;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Net;

namespace BarberShop.API.Middleware;

public class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger)
    {
        _logger = logger;
    }

    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;

        // A lost race is not a fault in the API — the request was allowed to
        // compete and simply arrived second — so it is not logged as one.
        // Every other exception still is.
        _logger.Log(
            exception is ConcurrencyConflictException ? LogLevel.Warning : LogLevel.Error,
            exception,
            "Unhandled exception. TraceId: {TraceId} | Path: {Path} | Method: {Method}",
            traceId,
            context.Request.Path,
            context.Request.Method);

        var statusCode = exception switch
        {
            // UnitOfWork.SaveAsync throws this when SQL Server rejects a
            // write because another request got there first: the booking key
            // refusing a duplicate slot, a deadlock victim, an update
            // conflict. UnitOfWork.RunLockedAsync also throws it when the
            // lock it waits for never comes. Only AppointmentsService.Create
            // and CreateRecurring catch it themselves, and not that last
            // kind; everywhere else (Update, ChangeStatus, DelayAppointments,
            // ...) it used to fall through to a 500, which tells the client
            // the server is broken when the right answer is "look again and
            // retry".
            ConcurrencyConflictException => HttpStatusCode.Conflict,
            ArgumentException => HttpStatusCode.BadRequest,
            UnauthorizedAccessException => HttpStatusCode.Unauthorized,
            KeyNotFoundException => HttpStatusCode.NotFound,
            InvalidOperationException => HttpStatusCode.Conflict,
            NotImplementedException => HttpStatusCode.NotImplemented,
            _ => HttpStatusCode.InternalServerError
        };

        context.Response.StatusCode = (int)statusCode;
        context.Response.ContentType = "application/json";

        var response = new
        {
            status = (int)statusCode,
            error = GetUserFriendlyMessage(exception, statusCode),
            traceId = traceId
        };

        await context.Response.WriteAsJsonAsync(response, cancellationToken);

        return true;
    }

    private static string GetUserFriendlyMessage(Exception exception, HttpStatusCode statusCode)
    {
        // Worded for the person in front of the screen, who can do something
        // about it, rather than the generic conflict text below.
        if (exception is ConcurrencyConflictException)
            return "Someone else changed this at the same moment. Refresh and try again.";

        return statusCode switch
        {
            HttpStatusCode.BadRequest => "The request could not be processed",
            HttpStatusCode.NotFound => "The requested resource was not found",
            HttpStatusCode.Conflict => "The request conflicts with the current state of the resource",
            HttpStatusCode.Unauthorized => "Unauthorized",
            HttpStatusCode.NotImplemented => "This feature is not implemented yet",
            _ => "An unexpected error occurred"
        };
    }
}
