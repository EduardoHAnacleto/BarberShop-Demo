using BarberShop.Application.Common;
using BarberShop.Application.DTOs;
using BarberShop.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace BarberShop.API.Controllers;

// Management endpoints require Admin; the /me endpoints let a client read and
// update their own linked customer record (needed by the client portal, which
// otherwise could not load or edit its own profile).
[ApiController]
[Authorize]
[Route("api/customers")]
public class CustomersController : ControllerBase
{
    private readonly ICustomersService _customersService;
    private readonly IUsersService _usersService;
    private readonly ILoyaltyService _loyaltyService;
    private readonly IAppointmentAccessService _access;
    private readonly IBookingTokenService _bookingTokens;

    public CustomersController(
        ICustomersService customersService,
        IUsersService usersService,
        ILoyaltyService loyaltyService,
        IAppointmentAccessService access,
        IBookingTokenService bookingTokens)
    {
        _customersService = customersService;
        _usersService = usersService;
        _loyaltyService = loyaltyService;
        _access = access;
        _bookingTokens = bookingTokens;
    }

    // The caller's user id, or null when nobody is signed in.
    private int? SignedInUserId
    {
        get
        {
            if (User.Identity?.IsAuthenticated != true)
                return null;

            var sub = User.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? User.FindFirstValue("sub");
            return int.TryParse(sub, out var id) && id > 0 ? id : null;
        }
    }

    // Resolves the caller's linked customerId from the JWT subject, or null.
    private async Task<int?> ResolveOwnCustomerIdAsync()
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");

        if (!int.TryParse(sub, out var userId))
            return null;

        var user = await _usersService.GetByIdAsync(userId);
        return user?.CustomerId;
    }

    // Own customer record — used by the client portal profile card.
    [HttpGet("me")]
    public async Task<IActionResult> GetMe()
    {
        var customerId = await ResolveOwnCustomerIdAsync();
        if (customerId == null)
            return NotFound();

        var result = await _customersService.GetByIdAsync(customerId.Value);
        return result == null ? NotFound() : Ok(result);
    }

    // Own loyalty progress — completed visit count and distance to the next
    // configurable reward. Used by the client portal profile card.
    [HttpGet("me/loyalty")]
    public async Task<IActionResult> GetMyLoyalty()
    {
        var customerId = await ResolveOwnCustomerIdAsync();
        if (customerId == null)
            return NotFound();

        return Ok(await _loyaltyService.GetStatusAsync(customerId.Value));
    }

    // Update own customer record — used by the client portal profile editor.
    [HttpPut("me")]
    public async Task<IActionResult> UpdateMe([FromBody] CustomerDTO dto)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var customerId = await ResolveOwnCustomerIdAsync();
        if (customerId == null)
            return NotFound();

        var result = await _customersService.Update(customerId.Value, dto);

        if (!result.Success)
            return BadRequest(result.Error);

        return result.Data == null ? NotFound() : Ok(result.Data);
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("all")]
    public async Task<IActionResult> GetAll()
    {
        var result = await _customersService.GetAllAsync();
        return Ok(result);
    }

    [Authorize(Roles = "Admin")]
    [HttpGet("all/paged")]
    public async Task<IActionResult> GetAllPaged([FromQuery] PaginationParams pagination)
    => Ok(await _customersService.GetAllAsync(pagination));


    [Authorize(Roles = "Admin")]
    [HttpGet("{id:int}")]
    public async Task<IActionResult> GetById(int id)
    {
        var result = await _customersService.GetByIdAsync(id);

        if (result == null)
            return NotFound();

        return Ok(result);
    }

    // Anonymous: the public /book flow creates a customer record inline for
    // first-time visitors who don't have an account yet, and for signed-in
    // users whose account has no customer linked. Also used by the admin
    // "New customer" form for authenticated admins.
    //
    // Creating a record is all this lets an anonymous caller do — it reads
    // nobody else's — so it stays open. What it hands back to a caller who
    // is not staff is the booking token for the record just created: the
    // booking endpoints, anonymous too, book for a customer only on a
    // caller's own account or with that token, so this visit can book for
    // the customer it entered and for no one else. Staff may book for
    // anyone and are given none.
    [AllowAnonymous]
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CustomerDTO dto)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var result = await _customersService.Create(dto);

        if (!result.Success)
            return BadRequest(result.Error);

        var customer = result.Data!;
        var bookingToken = await _access.IsStaffAsync(SignedInUserId, User.IsInRole("Admin"))
            ? null
            : _bookingTokens.Issue(customer.Id);

        return CreatedAtAction(
            nameof(GetById),
            new { id = customer.Id },
            CreatedCustomerDTO.From(customer, bookingToken));
    }

    [Authorize(Roles = "Admin")]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, [FromBody] CustomerDTO dto)
    {
        if (!ModelState.IsValid)
            return BadRequest(ModelState);

        var result = await _customersService.Update(id, dto);

        if (!result.Success)
            return BadRequest(result.Error);

        if (result.Data == null)
            return NotFound();

        return Ok(result.Data);
    }

    [Authorize(Roles = "Admin")]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var result = await _customersService.Delete(id);

        if (!result.Success)
            return BadRequest(result.Error);

        return NoContent();
    }
}