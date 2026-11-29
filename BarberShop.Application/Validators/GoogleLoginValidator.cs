using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class GoogleLoginValidator : AbstractValidator<GoogleLoginDTO>
{
    public GoogleLoginValidator()
    {
        // Shape only. Whether the token is genuine is Google's to say, and
        // AuthService asks it.
        RuleFor(x => x.IdToken)
            .NotEmpty().WithMessage("IdToken is required.");
    }
}
