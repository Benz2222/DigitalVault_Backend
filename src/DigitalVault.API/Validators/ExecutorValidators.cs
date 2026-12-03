using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Executor;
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

public sealed class PagingQueryValidator : AbstractValidator<PagingQuery>
{
    public PagingQueryValidator()
    {
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ExecutorAssignmentFilterQueryValidator : AbstractValidator<ExecutorAssignmentFilterQuery>
{
    public ExecutorAssignmentFilterQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(30);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}
