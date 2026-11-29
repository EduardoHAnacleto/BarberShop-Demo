using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class ForgotPasswordValidator : AbstractValidator<ForgotPasswordDTO>
{
    public ForgotPasswordValidator()
    {
        // The endpoint answers the same way whether or not the address is
        // registered, so nobody can enumerate accounts with it. Shape is still
        // worth checking: a malformed address can only be a mistake.
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("Email is invalid.")
            .MaximumLength(200).WithMessage("Email must not exceed 200 characters.");
    }
}
