using DigitalVault.BLL.DTOs.Beneficiary;

namespace DigitalVault.BLL.Interfaces;

public interface IBeneficiaryReceiptService
{
    Task<BeneficiaryReceiptDto> ConfirmReceiptAsync(
        int grantId, ConfirmReceiptRequest request, CancellationToken ct = default);
}
