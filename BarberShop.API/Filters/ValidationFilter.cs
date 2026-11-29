using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BarberShop.API.Filters;

/// <summary>
/// Runs the registered FluentValidation validator for every model an action
/// receives, before the action runs, and writes any failures into ModelState.
///
/// This is the piece that was missing. The validators existed and were
/// registered with <c>AddValidatorsFromAssemblyContaining</c>, and every
/// controller already opened with <c>if (!ModelState.IsValid) return
/// BadRequest(ModelState)</c> — but nothing ever put anything in ModelState,
/// because no DTO carries a DataAnnotation either. So the check passed
/// unconditionally and the API accepted whatever bound: a 700-character field
/// that the column could not hold came back as a 500, and
/// <c>{"email":"not-an-email","password":"a"}</c> created an account.
///
/// A filter rather than the <c>FluentValidation.AspNetCore</c> package: that
/// package's own documentation no longer recommends it for new work — it hooks
/// the MVC model-binding pipeline, which is synchronous, so an async rule
/// throws at runtime. A filter runs async.
///
/// It also rejects the request itself rather than leaving that to the action.
/// Filling ModelState alone only helped the actions that happened to open
/// with an <c>if (!ModelState.IsValid)</c> check, and about a dozen did not —
/// change-password, the paged lists, status change, batch cancel and delay,
/// closures and both schedule editors ran with whatever bound, their
/// validators written and never consulted. <c>[ApiController]</c>'s automatic
/// 400 does not cover for them either: it runs before this filter, while
/// ModelState still holds only binding errors.
/// </summary>
public sealed class ValidationFilter : IAsyncActionFilter
{
    private readonly IServiceProvider _services;

    public ValidationFilter(IServiceProvider services) => _services = services;

    public async Task OnActionExecutionAsync(
        ActionExecutingContext context,
        ActionExecutionDelegate next)
    {
        foreach (var (name, argument) in context.ActionArguments)
        {
            if (argument is null) continue;

            // Resolved by the argument's runtime type, so a model with no
            // validator simply passes through — this never fails closed on an
            // action nobody has written rules for yet.
            var validatorType = typeof(IValidator<>).MakeGenericType(argument.GetType());
            if (_services.GetService(validatorType) is not IValidator validator) continue;

            var contextType = typeof(ValidationContext<>).MakeGenericType(argument.GetType());
            var validationContext = (IValidationContext)Activator.CreateInstance(contextType, argument)!;

            var result = await validator.ValidateAsync(validationContext, context.HttpContext.RequestAborted);

            foreach (var failure in result.Errors)
            {
                // Keyed by the property alone, which is what a client reading
                // the ProblemDetails expects and what DataAnnotations would
                // have produced. `name` is the parameter name, which is an
                // implementation detail of the action signature.
                context.ModelState.AddModelError(failure.PropertyName, failure.ErrorMessage);
            }
        }

        // Every argument is validated before deciding, so the client sees all
        // of its mistakes in one response rather than one per round trip.
        //
        // The same body the controllers' own BadRequest(ModelState) returns,
        // so a client cannot tell which of the two refused it — and the
        // explicit checks still in the actions stay correct, merely redundant.
        if (!context.ModelState.IsValid)
        {
            context.Result = new BadRequestObjectResult(context.ModelState);
            return;
        }

        await next();
    }
}
