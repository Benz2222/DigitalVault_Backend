namespace DigitalVault.API.Models;

public sealed record AdminUserFilterQuery(
    string? Role = null,
    string? Status = null,
    string? Search = null,
    int Page = 1,
    int PageSize = 20);

public sealed record SecurityAlertFilterQuery(
    string? Severity = null,
    string? Status = null,
    int Page = 1,
    int PageSize = 20);

public sealed record AdminAuditLogFilterQuery(
    int? ActorUserId = null,
    string? Action = null,
    string? EntityType = null,
    int? EntityId = null,
    string? Outcome = null,
    DateTime? From = null,
    DateTime? To = null,
    int Page = 1,
    int PageSize = 20);

public sealed record AdminPaymentFilterQuery(
    string? Status = null,
    int? PlanId = null,
    int? UserId = null,
    string? Search = null,
    string? TransactionCode = null,
    DateTime? From = null,
    DateTime? To = null,
    int Page = 1,
    int PageSize = 20);

public sealed record AdminSubscriptionFilterQuery(
    int? PlanId = null,
    string? Status = null,
    string? Search = null,
    DateTime? From = null,
    DateTime? To = null,
    int Page = 1,
    int PageSize = 20);
