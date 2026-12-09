using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Admin;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class AdminUserFilterQueryValidator : AbstractValidator<AdminUserFilterQuery>
{
    public AdminUserFilterQueryValidator()
    {
        RuleFor(x => x.Role).MaximumLength(30);
        RuleFor(x => x.Status).MaximumLength(30);
        RuleFor(x => x.Search).MaximumLength(150);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class CreateAdminUserRequestValidator : AbstractValidator<CreateAdminUserRequest>
{
    public CreateAdminUserRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).NotEmpty().MaximumLength(150).EmailAddress();
        RuleFor(x => x.Role).NotEmpty().MaximumLength(30);
    }
}

public sealed class UpdateAdminUserRequestValidator : AbstractValidator<UpdateAdminUserRequest>
{
    public UpdateAdminUserRequestValidator()
    {
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).NotEmpty().MaximumLength(150).EmailAddress();
    }
}

public sealed class UpdateUserRolesRequestValidator : AbstractValidator<UpdateUserRolesRequest>
{
    public UpdateUserRolesRequestValidator()
    {
        RuleFor(x => x.Roles).NotNull().NotEmpty();
    }
}

public sealed class LockUserRequestValidator : AbstractValidator<LockUserRequest>
{
    public LockUserRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class UpdateProfessionalProfileRequestValidator : AbstractValidator<UpdateProfessionalProfileRequest>
{
    public UpdateProfessionalProfileRequestValidator()
    {
        RuleFor(x => x.MaxActiveCases).InclusiveBetween(1, 100);
        RuleFor(x => x.LicenseNumber).MaximumLength(100);
        RuleFor(x => x.Organization).MaximumLength(150);
    }
}

public sealed class AdminReassignExecutorRequestValidator : AbstractValidator<AdminReassignExecutorRequest>
{
    public AdminReassignExecutorRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class AdminReassignVerifierRequestValidator : AbstractValidator<AdminReassignVerifierRequest>
{
    public AdminReassignVerifierRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class AdminCancelCaseRequestValidator : AbstractValidator<AdminCancelCaseRequest>
{
    public AdminCancelCaseRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class UpdateSystemSettingRequestValidator : AbstractValidator<UpdateSystemSettingRequest>
{
    public UpdateSystemSettingRequestValidator()
    {
        RuleFor(x => x.Value).NotEmpty().MaximumLength(2000);
    }
}

public sealed class ResolveSecurityAlertRequestValidator : AbstractValidator<ResolveSecurityAlertRequest>
{
    public ResolveSecurityAlertRequestValidator()
    {
        RuleFor(x => x.Note).NotEmpty().MaximumLength(1000);
    }
}

public sealed class SecurityAlertFilterQueryValidator : AbstractValidator<SecurityAlertFilterQuery>
{
    public SecurityAlertFilterQueryValidator()
    {
        RuleFor(x => x.Severity).MaximumLength(20);
        RuleFor(x => x.Status).MaximumLength(20);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class AdminAuditLogFilterQueryValidator : AbstractValidator<AdminAuditLogFilterQuery>
{
    public AdminAuditLogFilterQueryValidator()
    {
        RuleFor(x => x.Action).MaximumLength(100);
        RuleFor(x => x.EntityType).MaximumLength(50);
        RuleFor(x => x.Outcome).MaximumLength(20);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class AdminPaymentFilterQueryValidator : AbstractValidator<AdminPaymentFilterQuery>
{
    public AdminPaymentFilterQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(20);
        RuleFor(x => x.Search).MaximumLength(150);
        RuleFor(x => x.TransactionCode).MaximumLength(100);
        RuleFor(x => x.PlanId).GreaterThan(0).When(x => x.PlanId.HasValue);
        RuleFor(x => x.UserId).GreaterThan(0).When(x => x.UserId.HasValue);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class AdminSubscriptionFilterQueryValidator : AbstractValidator<AdminSubscriptionFilterQuery>
{
    public AdminSubscriptionFilterQueryValidator()
    {
        RuleFor(x => x.Status).MaximumLength(20);
        RuleFor(x => x.Search).MaximumLength(150);
        RuleFor(x => x.PlanId).GreaterThan(0).When(x => x.PlanId.HasValue);
        RuleFor(x => x.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class CreateSubscriptionPlanRequestValidator : AbstractValidator<CreateSubscriptionPlanRequest>
{
    public CreateSubscriptionPlanRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0).LessThanOrEqualTo(100_000_000_000m);
        RuleFor(x => x.DurationDays).InclusiveBetween(0, 3650);
        RuleFor(x => x.DurationDays).GreaterThan(0).When(x => x.Price > 0);
        RuleFor(x => x.MaxVaults).GreaterThan(0).LessThanOrEqualTo(100_000);
        RuleFor(x => x.MaxStorageBytes).GreaterThan(0);
    }
}

public sealed class UpdateSubscriptionPlanRequestValidator : AbstractValidator<UpdateSubscriptionPlanRequest>
{
    public UpdateSubscriptionPlanRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Price).GreaterThanOrEqualTo(0).LessThanOrEqualTo(100_000_000_000m);
        RuleFor(x => x.DurationDays).InclusiveBetween(0, 3650);
        RuleFor(x => x.DurationDays).GreaterThan(0).When(x => x.Price > 0);
        RuleFor(x => x.MaxVaults).GreaterThan(0).LessThanOrEqualTo(100_000);
        RuleFor(x => x.MaxStorageBytes).GreaterThan(0);
    }
}

public sealed class GrantSubscriptionRequestValidator : AbstractValidator<GrantSubscriptionRequest>
{
    public GrantSubscriptionRequestValidator()
    {
        RuleFor(x => x.PlanId).GreaterThan(0);
        RuleFor(x => x.DurationDays).InclusiveBetween(1, 3650).When(x => x.DurationDays.HasValue);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class ExtendSubscriptionRequestValidator : AbstractValidator<ExtendSubscriptionRequest>
{
    public ExtendSubscriptionRequestValidator()
    {
        RuleFor(x => x.Days).InclusiveBetween(1, 3650);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

public sealed class CancelSubscriptionRequestValidator : AbstractValidator<CancelSubscriptionRequest>
{
    public CancelSubscriptionRequestValidator()
    {
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}
