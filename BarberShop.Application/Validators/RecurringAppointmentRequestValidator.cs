using BarberShop.Application.DTOs;
using FluentValidation;

namespace BarberShop.Application.Validators;

public class RecurringAppointmentRequestValidator
    : AbstractValidator<RecurringAppointmentRequestDTO>
{
    public RecurringAppointmentRequestValidator()
    {
        RuleFor(x => x.WorkerId)
            .GreaterThan(0).WithMessage("WorkerId must be greater than 0.");

        RuleFor(x => x.CustomerId)
            .GreaterThan(0).WithMessage("CustomerId must be greater than 0.");

        RuleFor(x => x.ServiceId)
            .GreaterThan(0).WithMessage("ServiceId must be greater than 0.");

        RuleFor(x => x.ExtraDetails)
            .MaximumLength(500).WithMessage("ExtraDetails must not exceed 500 characters.");

        // RepeatWeeks is not checked here. AppointmentsService.CreateRecurring
        // already bounds it to 1..12 and says so in its own words; a second
        // rule would answer first and with a different message. Nor is
        // ScheduledFor — same naive-wall-clock reason as
        // AppointmentRequestValidator.
    }
}
