using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class ChangePasswordValidator : AbstractValidator<ChangePasswordDTO>
{
    public ChangePasswordValidator()
    {
        RuleFor(x => x.CurrentPassword)
            .NotEmpty().WithMessage("CurrentPassword is required.");

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithMessage("NewPassword is required.")
            .MinimumLength(PasswordRules.MinimumNew)
            .WithMessage($"NewPassword must be at least {PasswordRules.MinimumNew} characters.");

        // Changing a password to itself is a no-op the user reads as success,
        // and it is worth saying so rather than quietly accepting it.
        RuleFor(x => x.NewPassword)
            .NotEqual(x => x.CurrentPassword)
            .WithMessage("NewPassword must differ from CurrentPassword.")
            .When(x => !string.IsNullOrEmpty(x.CurrentPassword));
    }
}
