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
