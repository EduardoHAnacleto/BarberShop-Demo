using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class ResetPasswordValidator : AbstractValidator<ResetPasswordDTO>
{
    public ResetPasswordValidator()
    {
        // 128 is the column width; a longer value cannot be a token this
        // system issued, and letting it reach the database turns a bad request
        // into a 500.
        RuleFor(x => x.Token)
            .NotEmpty().WithMessage("Token is required.")
            .MaximumLength(128).WithMessage("Token is invalid.");

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithMessage("NewPassword is required.")
            .MinimumLength(PasswordRules.MinimumNew)
            .WithMessage($"NewPassword must be at least {PasswordRules.MinimumNew} characters.");
    }
}
