using DigitalVault.BLL.DTOs.Owner;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class HaltCaseRequestValidator : AbstractValidator<HaltCaseRequest>
{
    public HaltCaseRequestValidator()
    {
        RuleFor(x => x.Reason).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(r => r.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(1000);
        RuleFor(x => x.OtpCode).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[0-9]{6}$").WithMessage("'{PropertyName}' must be a 6-digit code.");
    }
}
