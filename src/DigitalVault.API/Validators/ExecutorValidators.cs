using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.Services.Owner;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class NominateExecutorRequestValidator : AbstractValidator<NominateExecutorRequest>
{
    public NominateExecutorRequestValidator()
    {
        RuleFor(x => x.ExecutorUserId).GreaterThan(0);
    }
}

public sealed class DeclineAssignmentRequestValidator : AbstractValidator<DeclineAssignmentRequest>
{
    public DeclineAssignmentRequestValidator()
    {
        RuleFor(x => x.Reason).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(r => r.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(500);
    }
}

public sealed class ExecutorAssignmentFilterQueryValidator : AbstractValidator<ExecutorAssignmentFilterQuery>
{
    public ExecutorAssignmentFilterQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(30);
        RuleFor(x => x.Page).InclusiveBetween(1, PagingRules.MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, PagingRules.MaxPageSize);
    }
}

public sealed class EligibleExecutorsQueryValidator : AbstractValidator<EligibleExecutorsQuery>
{
    public EligibleExecutorsQueryValidator()
    {
        RuleFor(x => x.VaultId).GreaterThan(0).When(x => x.VaultId.HasValue);
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.Page).InclusiveBetween(1, PagingRules.MaxPage);
        RuleFor(x => x.PageSize).InclusiveBetween(1, PagingRules.MaxPageSize);
    }
}
