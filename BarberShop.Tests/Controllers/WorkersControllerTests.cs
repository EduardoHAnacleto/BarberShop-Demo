using BarberShop.API.Controllers;
using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BarberShop.Tests.Controllers;

/// <summary>
/// The worker reads are anonymous, and used to send every barber's personal
/// data to anyone. These check what actually goes on the wire — the response
/// value serialized as the API serializes it — for each kind of caller.
/// </summary>
public class WorkersControllerTests
{
    private static readonly string[] PersonalFields =
        ["email", "phoneNumber", "address", "dateOfBirth", "wagePerHour"];

    private readonly Mock<IWorkersService> _workers = new();
    private readonly WorkersController _sut;

    public WorkersControllerTests()
    {
        _sut = new WorkersController(_workers.Object, new Mock<IAvailabilityService>().Object);

        _workers.Setup(w => w.GetAllAsync()).ReturnsAsync([MakeWorker()]);
        _workers.Setup(w => w.GetByIdAsync(7)).ReturnsAsync(MakeWorker());
        _workers.Setup(w => w.GetWorkersByService(2)).ReturnsAsync([MakeWorker()]);
        _workers.Setup(w => w.GetAllAsync(It.IsAny<PaginationParams>()))
            .ReturnsAsync((PaginationParams p) => PagedResult<WorkerDTO>.Create([MakeWorker()], 1, p));
    }

    private static WorkerDTO MakeWorker() => new()
    {
        Id = 7,
        Name = "John Barber",
        Position = "Senior Barber",
        Email = "john@example.com",
        PhoneNumber = "021 555 0100",
        Address = "1 Queen Street",
        DateOfBirth = new DateTime(1990, 5, 17),
        WagePerHour = 32.5m,
        ProvidedServices = [new ServiceDTO { Id = 2, Name = "Haircut", Duration = 30, Price = 35 }],
    };

    // null: anonymous. Otherwise a signed-in caller with that role.
    private void SetCaller(string? role)
    {
        var identity = role is null
            ? new ClaimsIdentity()
            : new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "1"), new Claim(ClaimTypes.Role, role)], "TestAuth");

        _sut.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) },
        };
    }

    // The response body as the client receives it: serialized by runtime
    // type with the web defaults (camelCase), as MVC does.
    private static JsonNode Body(IActionResult result)
    {
        var ok = result.Should().BeOfType<OkObjectResult>().Subject;
        var json = JsonSerializer.Serialize(ok.Value, ok.Value!.GetType(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return JsonNode.Parse(json)!;
    }

    private static JsonObject OnlyWorker(JsonNode body) =>
        (body is JsonArray list ? list : body["items"]!.AsArray()).Should().ContainSingle().Subject!.AsObject();

    private Task<IActionResult> Call(string endpoint) => endpoint switch
    {
        "all" => _sut.GetAll(),
        "paged" => _sut.GetAllPaged(new PaginationParams { Page = 1, PageSize = 10 }),
        "byId" => _sut.GetById(7),
        "byService" => _sut.GetWorkersByService(2),
        _ => throw new ArgumentOutOfRangeException(nameof(endpoint)),
    };

    public static TheoryData<string, string?> EveryEndpointForNonAdmins()
    {
        var data = new TheoryData<string, string?>();
        foreach (var endpoint in new[] { "all", "paged", "byId", "byService" })
            foreach (var role in new string?[] { null, "Client", "User" })
                data.Add(endpoint, role);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryEndpointForNonAdmins))]
    public async Task NonAdminCallers_GetNoPersonalData(string endpoint, string? role)
    {
        SetCaller(role);

        var body = Body(await Call(endpoint));
        var worker = endpoint == "byId" ? body.AsObject() : OnlyWorker(body);

        worker.Select(p => p.Key).Should().NotContain(PersonalFields);

        // Still everything the landing page and the booking flow read.
        worker["id"]!.GetValue<int>().Should().Be(7);
        worker["name"]!.GetValue<string>().Should().Be("John Barber");
        worker["position"]!.GetValue<string>().Should().Be("Senior Barber");
        worker["providedServices"]!.AsArray().Should().ContainSingle()
            .Which!["name"]!.GetValue<string>().Should().Be("Haircut");
        worker["servicesId"]!.AsArray().Should().BeEmpty();
    }

    [Theory]
    [InlineData("all")]
    [InlineData("paged")]
    [InlineData("byId")]
    [InlineData("byService")]
    public async Task AnAdmin_GetsTheFullWorker(string endpoint)
    {
        SetCaller("Admin");

        var body = Body(await Call(endpoint));
        var worker = endpoint == "byId" ? body.AsObject() : OnlyWorker(body);

        worker.Select(p => p.Key).Should().Contain(PersonalFields);
        worker["email"]!.GetValue<string>().Should().Be("john@example.com");
        worker["wagePerHour"]!.GetValue<decimal>().Should().Be(32.5m);
    }

    [Fact]
    public async Task GetAllPaged_ForTheAnonymous_KeepsThePagingFigures()
    {
        SetCaller(null);

        var body = Body(await _sut.GetAllPaged(new PaginationParams { Page = 1, PageSize = 10 }));

        body["totalCount"]!.GetValue<int>().Should().Be(1);
        body["page"]!.GetValue<int>().Should().Be(1);
        body["pageSize"]!.GetValue<int>().Should().Be(10);
    }

    [Fact]
    public async Task EveryCaller_ReadsTheSameServiceResult()
    {
        // Shaped after the service answers, so the service (and its cached
        // list) is asked the same question whoever is calling.
        SetCaller(null);
        await _sut.GetAll();
        SetCaller("Admin");
        await _sut.GetAll();

        _workers.Verify(w => w.GetAllAsync(), Times.Exactly(2));
    }
}
