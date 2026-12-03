using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;

namespace DigitalVault.BLL.Integrations;

/// <summary>Deterministic offline mock of an external digital-signature verification provider (LEG-2).</summary>
public sealed class MockSignatureService : ISignatureService
{
    public const string ProviderName = "DigitalVault.MockSignatureProvider";
    public const string DefaultAlgorithm = "RSA-SHA256";

    private readonly IClock _clock;

    public MockSignatureService(IClock clock)
    {
        _clock = clock;
    }

    public Task<VerifySignatureResultDto> VerifyDocumentSignatureAsync(
        byte[] documentContent,
        string fileName,
        string contentType,
        string expectedSha256,
        string documentType,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(documentContent);
        ct.ThrowIfCancellationRequested();

        var actualSha256 = documentContent.Length > 0
            ? FileValidationRules.ComputeSha256Hex(documentContent)
            : string.Empty;

        var valid = documentContent.Length > 0
            && !string.IsNullOrWhiteSpace(expectedSha256)
            && string.Equals(actualSha256, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)
            && FileValidationRules.MatchesMagicBytes(documentContent, contentType);

        var hashPrefix = actualSha256.Length >= 8
            ? actualSha256[..8].ToUpperInvariant()
            : "INVALID";

        var signer = valid
            ? $"Civil Registry Authority (Mock-{hashPrefix})"
            : "Unknown / Unverified Signer";

        var result = new VerifySignatureResultDto(
            Valid: valid,
            Signer: signer,
            Algorithm: DefaultAlgorithm,
            VerifiedAt: _clock.UtcNow,
            Provider: ProviderName);

        return Task.FromResult(result);
    }
}
