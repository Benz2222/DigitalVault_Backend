namespace DigitalVault.API.Models;

public sealed record UploadDeathCertificateForm(IFormFile? File);

public sealed record UploadHandoverDocumentForm(IFormFile? File, string? DocumentType);

public sealed record CompleteHandoverForm(string? Note, IFormFile? File);

public sealed record HandoverCaseFilterQuery(string? Status = null, int Page = 1, int PageSize = 20);

public sealed record LegalCaseFilterQuery(string? Status = null, int Page = 1, int PageSize = 20);

public sealed record LegalHistoryFilterQuery(string? Decision = null, int Page = 1, int PageSize = 20);
