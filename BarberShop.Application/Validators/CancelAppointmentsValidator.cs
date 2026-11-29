using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class CancelAppointmentsValidator : AbstractValidator<CancelAppointmentsDTO>
{
    public CancelAppointmentsValidator()
    {
        RuleFor(x => x.IdList)
            .NotEmpty().WithMessage("IdList must contain at least one id.");

        RuleForEach(x => x.IdList)
            .GreaterThan(0).WithMessage("Every id must be greater than 0.");
    }
}
