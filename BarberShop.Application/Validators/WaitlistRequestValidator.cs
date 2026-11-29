using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class WaitlistRequestValidator : AbstractValidator<WaitlistRequestDTO>
{
    public WaitlistRequestValidator()
    {
        RuleFor(x => x.WorkerId)
            .GreaterThan(0).WithMessage("WorkerId must be greater than 0.");

        RuleFor(x => x.ServiceId)
            .GreaterThan(0).WithMessage("ServiceId must be greater than 0.");

        // That a date was sent at all — an unset DateTime binds to MinValue,
        // which would sit in the waitlist for ever. Not compared against now:
        // like ScheduledFor this is naive shop wall-clock and UtcNow is the
        // wrong side of the shop's offset. See AppointmentRequestValidator.
        RuleFor(x => x.PreferredDate)
            .NotEqual(default(DateTime)).WithMessage("PreferredDate is required.");
    }
}
