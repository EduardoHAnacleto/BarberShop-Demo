using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class DelayAppointmentsValidator : AbstractValidator<DelayAppointmentsDTO>
{
    public DelayAppointmentsValidator()
    {
        RuleFor(x => x.IdList)
            .NotEmpty().WithMessage("IdList must contain at least one id.");

        RuleForEach(x => x.IdList)
            .GreaterThan(0).WithMessage("Every id must be greater than 0.");

        // Forwards, and by something. A negative span would move the batch
        // into the past, where the booking guards refuse to put it anyway, and
        // zero is a no-op dressed up as an action.
        RuleFor(x => x.TimeSpan)
            .GreaterThan(TimeSpan.Zero).WithMessage("TimeSpan must be positive.");
    }
}
