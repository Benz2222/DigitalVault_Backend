using DigitalVault.BLL.DTOs.Owner;

namespace DigitalVault.BLL.Interfaces;

public interface IOwnerHandoverService
{
    Task<RequestStepUpResponse> RequestHaltStepUpAsync(CancellationToken ct = default);

    Task<HaltCaseResultDto> HaltCaseAsync(int caseId, HaltCaseRequest request, CancellationToken ct = default);
}
