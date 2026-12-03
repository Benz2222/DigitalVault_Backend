namespace DigitalVault.API.Models;

public sealed record PagingQuery(int Page = 1, int PageSize = 20);

public sealed record ExecutorAssignmentFilterQuery(string? Status = null, int Page = 1, int PageSize = 20);
