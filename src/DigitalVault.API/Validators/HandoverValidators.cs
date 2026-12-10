using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Handover;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class DeclineCaseRequestValidator : AbstractValidator<DeclineCaseRequest>
{
    public DeclineCaseRequestValidator()
    {
        RuleFor(x => x.Reason).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(r => r.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(1000);
    }
}

public sealed class SubmitHandoverRequestValidator : AbstractValidator<SubmitHandoverRequest>
{
    public SubmitHandoverRequestValidator()
    {
        RuleFor(x => x.Note).MaximumLength(1000);
    }
}

public sealed class ReleaseHandoverRequestValidator : AbstractValidator<ReleaseHandoverRequest>
{
    public ReleaseHandoverRequestValidator()
    {
        RuleFor(x => x.Note).MaximumLength(1000);
    }
}

public sealed class CompleteHandoverRequestValidator : AbstractValidator<CompleteHandoverRequest>
{
    public CompleteHandoverRequestValidator()
    {
        RuleFor(x => x.Note).MaximumLength(1000);
    }
}

public sealed class HandoverCaseFilterQueryValidator : AbstractValidator<HandoverCaseFilterQuery>
{
    public HandoverCaseFilterQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(30);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class UploadDeathCertificateFormValidator : AbstractValidator<UploadDeathCertificateForm>
{
    public UploadDeathCertificateFormValidator()
    {
        RuleFor(x => x.File).NotNull();
    }
}

public sealed class UploadHandoverDocumentFormValidator : AbstractValidator<UploadHandoverDocumentForm>
{
    public UploadHandoverDocumentFormValidator()
    {
        RuleFor(x => x.File).NotNull();
        RuleFor(x => x.DocumentType).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(IsAllowedDocumentType)
            .WithMessage("DocumentType must be SupportingEvidence or AdditionalInformation.");
    }

    private static bool IsAllowedDocumentType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return string.Equals(trimmed, "SupportingEvidence", StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "AdditionalInformation", StringComparison.OrdinalIgnoreCase);
    }
}
