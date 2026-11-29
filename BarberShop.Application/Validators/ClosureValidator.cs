using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class ClosureValidator : AbstractValidator<ClosureDTO>
{
    public ClosureValidator()
    {
        RuleFor(x => x.ClosedFrom)
            .NotEqual(default(DateTime)).WithMessage("ClosedFrom is required.");

        RuleFor(x => x.ClosedUntil)
            .GreaterThan(x => x.ClosedFrom)
            .WithMessage("ClosedUntil must be after ClosedFrom.")
            .When(x => x.ClosedUntil.HasValue && x.ClosedUntil != default(DateTime));

        // 200 is the HolidayReason column width.
        RuleFor(x => x.Reason)
            .MaximumLength(200).WithMessage("Reason must not exceed 200 characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.Reason));

        RuleFor(x => x.ClosureType)
            .IsInEnum().WithMessage("ClosureType is invalid.");
    }
}
