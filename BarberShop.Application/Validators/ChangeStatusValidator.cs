using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class ChangeStatusValidator : AbstractValidator<ChangeStatusDTO>
{
    public ChangeStatusValidator()
    {
        // Without this an out-of-range integer binds straight onto the enum
        // and is stored: the row then has a status nothing in the system can
        // render, and it is counted by neither the Scheduled nor the Cancelled
        // KPI.
        RuleFor(x => x.Status)
            .IsInEnum().WithMessage("Status is invalid.");
    }
}
