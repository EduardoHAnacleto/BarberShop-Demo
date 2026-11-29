using BarberShop.API.Filters;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Validators;
using BarberShop.Domain.Enums;
using BarberShop.Domain.Models;
using FluentAssertions;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace BarberShop.Tests.Filters;

/// <summary>
/// The filter used to fill ModelState and then call the action regardless,
/// so only actions with their own <c>if (!ModelState.IsValid)</c> refused bad
/// input. These run it against the validators Program.cs registers — the real
/// set, discovered the same way — so a rule that would refuse a request the
/// frontend really sends shows up here and not as a 400 in production.
/// </summary>
public class ValidationFilterTests
{
    private static readonly IServiceProvider Validators = new ServiceCollection()
        .AddValidatorsFromAssemblyContaining<LoginValidator>()
        .BuildServiceProvider();

    private static async Task<(ActionExecutingContext Context, bool ActionRan)> RunAsync(
        params (string Name, object? Value)[] arguments)
    {
        var actionContext = new ActionContext(
            new DefaultHttpContext(), new RouteData(), new ActionDescriptor());

        var context = new ActionExecutingContext(
            actionContext,
            new List<IFilterMetadata>(),
            arguments.ToDictionary(a => a.Name, a => a.Value),
            controller: new object());

        var actionRan = false;
        Task<ActionExecutedContext> Next()
        {
            actionRan = true;
            return Task.FromResult(
                new ActionExecutedContext(actionContext, new List<IFilterMetadata>(), new object()));
        }

        await new ValidationFilter(Validators).OnActionExecutionAsync(context, Next);
        return (context, actionRan);
    }

    [Fact]
    public async Task InvalidModel_IsRefusedWith400_AndTheActionNeverRuns()
    {
        // ChangePassword has no ModelState check of its own: before the filter
        // short-circuited, this four-character password reached the service.
        var (context, actionRan) = await RunAsync(
            ("dto", new ChangePasswordDTO { CurrentPassword = "OldPass@123", NewPassword = "abc" }));

        actionRan.Should().BeFalse();
        var badRequest = context.Result.Should().BeOfType<BadRequestObjectResult>().Subject;
        badRequest.StatusCode.Should().Be(StatusCodes.Status400BadRequest);

        // Same body as the controllers' own BadRequest(ModelState).
        badRequest.Value.Should().BeOfType<SerializableError>()
            .Which.Should().ContainKey("NewPassword");
    }

    [Fact]
    public async Task ValidModel_RunsTheAction()
    {
        var (context, actionRan) = await RunAsync(
            ("dto", new ChangePasswordDTO { CurrentPassword = "OldPass@123", NewPassword = "NewPass@456" }));

        actionRan.Should().BeTrue();
        context.Result.Should().BeNull();
        context.ModelState.IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ArgumentsWithoutAValidator_PassThrough()
    {
        var (context, actionRan) = await RunAsync(("id", 7), ("day", DayOfWeek.Monday), ("missing", null));

        actionRan.Should().BeTrue();
        context.Result.Should().BeNull();
    }

    [Fact]
    public async Task EveryArgumentIsValidated_BeforeTheRequestIsRefused()
    {
        var (context, actionRan) = await RunAsync(
            ("pagination", new PaginationParams { Page = 0 }),
            ("dto", new ChangeStatusDTO { Status = (Status)42 }));

        actionRan.Should().BeFalse();
        context.ModelState.Keys.Should().Contain(["Page", "Status"]);
    }

    // What the frontend actually sends to each action the short-circuit newly
    // guards (composables/useApi.ts and the pages that call it). Each must
    // still get through, or turning the filter on breaks a working screen.
    public static TheoryData<object> FrontendPayloads() => new()
    {
        // pages/admin/worker-schedules.vue: the worker and the day are in the
        // route, and the body carries no workerId.
        new WorkerScheduleDTO
        {
            DayOfWeek = DayOfWeek.Monday, IsOpen = true,
            OpenTime = TimeSpan.FromHours(9), CloseTime = TimeSpan.FromHours(17),
            BreakStart = TimeSpan.FromHours(12), BreakEnd = TimeSpan.FromHours(13),
        },
        // A closed day sends no hours at all.
        new WorkerScheduleDTO { DayOfWeek = DayOfWeek.Sunday, IsOpen = false },
        // pages/admin/schedule.vue, one row of the weekly table.
        new BusinessScheduleDTO
        {
            DayOfWeek = DayOfWeek.Tuesday, IsOpen = true,
            OpenTime = TimeSpan.FromHours(9), CloseTime = TimeSpan.FromHours(18),
        },
        // pages/admin/schedule.vue closures: until-next-opening omits closedUntil.
        new ClosureDTO
        {
            ClosedFrom = new DateTime(2026, 12, 24, 9, 0, 0), Reason = "Christmas",
            ClosureType = ClosureType.UntilNextOpening,
        },
        new ClosureDTO
        {
            ClosedFrom = new DateTime(2026, 12, 24, 9, 0, 0),
            ClosedUntil = new DateTime(2026, 12, 27, 9, 0, 0),
            Reason = "Holidays", ClosureType = ClosureType.UntilSpecificDate,
        },
        // pages/worker.vue: start, complete, no-show.
        new ChangeStatusDTO { Status = Status.OnGoing },
        new ChangeStatusDTO { Status = Status.Completed },
        new ChangeStatusDTO { Status = Status.Cancelled },
        // stores/appointments.ts: cancel and delay ("HH:MM:00", 1..1439 min).
        new CancelAppointmentsDTO { IdList = [12] },
        new DelayAppointmentsDTO { IdList = [12, 13], TimeSpan = TimeSpan.FromMinutes(30) },
        // pages/my.vue: the form already holds the new password to eight.
        new ChangePasswordDTO { CurrentPassword = "OldPass@123", NewPassword = "NewPass@456" },
        // No client sends paging today; the defaults must still be valid.
        new PaginationParams(),
        // pages/admin/users.vue: a new user, and an edit, which sends an
        // empty password to keep the current one. It always sends isActive.
        new UserRequestDTO
        {
            Email = "new@barbershop.com", PasswordHash = "NewPass@456",
            UserRole = UserRoles.Client, IsActive = true,
        },
        new UserRequestDTO
        {
            Email = "john@barbershop.com", PasswordHash = "",
            UserRole = UserRoles.Admin, IsActive = false, WorkerId = 3,
        },
        // Another client may leave isActive out, which keeps the account
        // as it is (UsersService.Update); nothing about that is invalid.
        System.Text.Json.JsonSerializer.Deserialize<UserRequestDTO>(
            """{ "email": "john@barbershop.com", "passwordHash": "", "userRole": 0 }""",
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!,
    };

    [Theory]
    [MemberData(nameof(FrontendPayloads))]
    public async Task RequestsTheFrontendSends_AreNotRefused(object payload)
    {
        var (context, actionRan) = await RunAsync(("dto", payload));

        context.ModelState.IsValid.Should().BeTrue(
            "the frontend sends this {0} and expects it accepted, but got: {1}",
            payload.GetType().Name,
            string.Join("; ", context.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage)));
        actionRan.Should().BeTrue();
    }
}
