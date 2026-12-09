using DigitalVault.BLL.DTOs.Payments;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class CreateVnPayPaymentRequestValidator : AbstractValidator<CreateVnPayPaymentRequest>
{
    public CreateVnPayPaymentRequestValidator()
    {
        RuleFor(x => x.PlanId).GreaterThan(0);
        RuleFor(x => x.ReturnUrl).MaximumLength(500);
    }
}
