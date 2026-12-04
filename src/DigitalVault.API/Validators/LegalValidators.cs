using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Legal;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class ApproveCaseRequestValidator : AbstractValidator<ApproveCaseRequest>
{
    public ApproveCaseRequestValidator()
    {
        RuleFor(x => x.Comment).MaximumLength(2000);
        RuleFor(x => x.Version)
            .Must(BeValidOptionalGuid)
            .WithMessage("'{PropertyName}' must be a valid GUID.");
    }

    internal static bool BeValidOptionalGuid(string? value)
        => string.IsNullOrWhiteSpace(value) || Guid.TryParse(value.Trim(), out _);
}

public sealed class RejectCaseRequestValidator : AbstractValidator<RejectCaseRequest>
{
    public RejectCaseRequestValidator()
    {
        RuleFor(x => x.Comment).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(c => c.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(2000);
        RuleFor(x => x.Version)
            .Must(ApproveCaseRequestValidator.BeValidOptionalGuid)
            .WithMessage("'{PropertyName}' must be a valid GUID.");
    }
}

public sealed class RequestAdditionalInfoRequestValidator : AbstractValidator<RequestAdditionalInfoRequest>
{
    public RequestAdditionalInfoRequestValidator()
    {
        RuleFor(x => x.Comment).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(c => c.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(2000);
        RuleFor(x => x.Version)
            .Must(ApproveCaseRequestValidator.BeValidOptionalGuid)
            .WithMessage("'{PropertyName}' must be a valid GUID.");
    }
}

public sealed class LegalCaseFilterQueryValidator : AbstractValidator<LegalCaseFilterQuery>
{
    public LegalCaseFilterQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(30);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class LegalHistoryFilterQueryValidator : AbstractValidator<LegalHistoryFilterQuery>
{
    public LegalHistoryFilterQueryValidator()
    {
        RuleFor(x => x.Decision).MaximumLength(30);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}
