using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class UserRequestValidator : AbstractValidator<UserRequestDTO>
{
    public UserRequestValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("Email is required.")
            .EmailAddress().WithMessage("Email is invalid.")
            .MaximumLength(200).WithMessage("Email must not exceed 200 characters.");

        // Only when one was supplied. The same DTO serves create and update,
        // and the admin users form sends an empty password on an edit to mean
        // "keep the current one" — UsersService.Update reads it that way.
        // NotEmpty here would reject every user edit the admin makes.
        //
        // Create does need one, and checks for it itself: that is a rule about
        // which operation this is, which the model cannot see.
        RuleFor(x => x.PasswordHash)
            .MinimumLength(PasswordRules.MinimumNew)
            .WithMessage($"Password must be at least {PasswordRules.MinimumNew} characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.PasswordHash));
    }
}
