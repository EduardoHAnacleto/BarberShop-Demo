using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class AppointmentRequestValidator : AbstractValidator<AppointmentRequestDTO>
{
    public AppointmentRequestValidator()
    {
        RuleFor(x => x.WorkerId)
            .GreaterThan(0).WithMessage("WorkerId must be greater than 0.");

        RuleFor(x => x.CustomerId)
            .GreaterThan(0).WithMessage("CustomerId must be greater than 0.");

        RuleFor(x => x.ServiceId)
            .GreaterThan(0).WithMessage("ServiceId must be greater than 0.");

        // No past-time rule here, deliberately. ScheduledFor is naive
        // wall-clock in the shop's own zone, and DateTime.UtcNow is not: the
        // comparison is wrong by the shop's offset in both directions. In
        // Pacific/Auckland it would have waved through bookings up to
        // thirteen hours past; in America/Sao_Paulo it would refuse bookings
        // three hours into the future. AppointmentsService owns that rule and
        // compares against IShopClock, which knows the zone — and its message
        // ("That time has already passed. Pick a later slot.") is the one the
        // UI shows.

        RuleFor(x => x.ExtraDetails)
            .MaximumLength(500).WithMessage("ExtraDetails must not exceed 500 characters.");
    }
}
