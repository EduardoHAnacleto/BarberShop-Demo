using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

/// <summary>
/// The self-service signup form. Until the validators were wired up this
/// endpoint accepted anything: {"email":"not-an-email","password":"a"} came
/// back 200 with a usable token and an account nobody could support.
///
/// Mirrors the register form in pages/register.vue, which asks for a name of
/// at least two characters, an address with an @ in it, and a password of
/// MIN_PASSWORD_LENGTH. The API must not be the stricter of the two, or the
/// form lets a user submit something the server then refuses.
/// </summary>
public class RegisterValidator : AbstractValidator<RegisterDTO>
{
    public RegisterValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("Name is required.")
            .MinimumLength(2).WithMessage("Name must be at least 2 characters.")
            .MaximumLength(100).WithMessage("Name must not exceed 100 characters.");

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("Email is invalid.")
            .MaximumLength(200).WithMessage("Email must not exceed 200 characters.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Password is required.")
            .MinimumLength(PasswordRules.MinimumNew)
            .WithMessage($"Password must be at least {PasswordRules.MinimumNew} characters.");

        RuleFor(x => x.PhoneNumber)
            .MaximumLength(20).WithMessage("PhoneNumber must not exceed 20 characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.PhoneNumber));

        // Only when one was given, and only that it is not in the future — an
        // age floor is a policy the shop has not stated.
        RuleFor(x => x.DateOfBirth)
            .LessThan(DateTime.UtcNow).WithMessage("DateOfBirth must be in the past.")
            .When(x => x.DateOfBirth.HasValue && x.DateOfBirth != DateTime.MinValue);
    }
}
