namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>One page of rows plus the total number of rows matching the query.</summary>
public sealed record PagedRows<T>(IReadOnlyList<T> Items, int TotalCount);
