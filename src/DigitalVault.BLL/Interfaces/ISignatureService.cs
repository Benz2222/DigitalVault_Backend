using DigitalVault.BLL.DTOs.Legal;

namespace DigitalVault.BLL.Interfaces;

public interface ISignatureService
{
    Task<VerifySignatureResultDto> VerifyDocumentSignatureAsync(
        byte[] documentContent,
        string fileName,
        string contentType,
        string expectedSha256,
        string documentType,
        CancellationToken ct = default);
}
