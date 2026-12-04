using DigitalVault.BLL.DTOs.Beneficiary;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class ConfirmReceiptRequestValidator : AbstractValidator<ConfirmReceiptRequest>
{
    public ConfirmReceiptRequestValidator()
    {
        RuleFor(x => x.Note).MaximumLength(1000);
    }
}

public sealed class StepUpVerifyRequestValidator : AbstractValidator<StepUpVerifyRequest>
{
    public StepUpVerifyRequestValidator()
    {
        RuleFor(x => x.ChallengeId).GreaterThan(0);
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[0-9]{6}$").WithMessage("'{PropertyName}' must be a 6-digit code.");
    }
}
