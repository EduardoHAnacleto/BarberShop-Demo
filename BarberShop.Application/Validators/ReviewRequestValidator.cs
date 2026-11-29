using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class ReviewRequestValidator : AbstractValidator<ReviewRequestDTO>
{
    public ReviewRequestValidator()
    {
        RuleFor(x => x.AppointmentId)
            .GreaterThan(0).WithMessage("AppointmentId must be greater than 0.");

        // Five stars, so one to five. Anything else is not a rating the UI can
        // render, and a 0 or a 7 would quietly skew every average.
        RuleFor(x => x.Rating)
            .InclusiveBetween(1, 5).WithMessage("Rating must be between 1 and 5.");

        // 1000 is the ReviewComment column width.
        RuleFor(x => x.Comment)
            .MaximumLength(1000).WithMessage("Comment must not exceed 1000 characters.")
            .When(x => !string.IsNullOrWhiteSpace(x.Comment));
    }
}
