using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.API.Models;

/// <summary>Paging query string: <c>page</c> (at least 1, default 1) and <c>pageSize</c> (1-100, default 20).</summary>
public class PagingQuery
{
    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 20;
}

public sealed class VaultListQuery : PagingQuery
{
    /// <summary>Optional filter: Draft, Active, UnderHandover, Released or Closed. Without it, Closed vaults are hidden.</summary>
    [ApiValues(ApiValueSets.VaultStatuses)]
    public string? Status { get; set; }
}

public sealed class AccessLogQuery : PagingQuery
{
    /// <summary>Optional inclusive lower bound (ISO 8601; a value without offset is taken as UTC).</summary>
    public DateTime? From { get; set; }

    /// <summary>Optional inclusive upper bound.</summary>
    public DateTime? To { get; set; }
}

public sealed class ExecutorAssignmentFilterQuery : PagingQuery
{
    public string? Status { get; set; }
}

public sealed class EligibleExecutorsQuery : PagingQuery
{
    public int? VaultId { get; set; }

    public string? Search { get; set; }
}

public sealed class NotificationListQuery : PagingQuery
{
    /// <summary>Optional filter: true = read, false = unread.</summary>
    public bool? IsRead { get; set; }
}
