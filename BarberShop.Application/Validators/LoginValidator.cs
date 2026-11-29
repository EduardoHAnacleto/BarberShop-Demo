using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class LoginValidator : AbstractValidator<LoginDTO>
{
    public LoginValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("Email is invalid.");

        // MinimumExisting, not MinimumNew — see PasswordRules. Raising this
        // to eight would lock out every account created under the old floor.
        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Password is required.")
            .MinimumLength(PasswordRules.MinimumExisting)
            .WithMessage($"Password must be at least {PasswordRules.MinimumExisting} characters.");
    }
}
