using DigitalVault.API.Authorization;
using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.DTOs.Vaults;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/vaults")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class VaultsController : ControllerBase
{
    private readonly IVaultActivationService _activation;
    private readonly IExecutorService _executors;

    public VaultsController(IVaultActivationService activation, IExecutorService executors)
    {
        _activation = activation;
        _executors = executors;
    }

    [HttpPost("{vaultId:int}/activate")]
    public async Task<ActionResult<VaultActivationResultDto>> Activate(int vaultId, CancellationToken ct)
        => Ok(await _activation.ActivateAsync(vaultId, ct));

    [HttpGet("{vaultId:int}/executor")]
    public async Task<ActionResult<VaultExecutorDto>> GetExecutor(int vaultId, CancellationToken ct)
        => Ok(await _executors.GetVaultExecutorAsync(vaultId, ct));

    [HttpPut("{vaultId:int}/executor")]
    public async Task<ActionResult<ExecutorAssignmentDto>> NominateExecutor(
        int vaultId, NominateExecutorRequest request, CancellationToken ct)
        => Ok(await _executors.NominateAsync(vaultId, request, ct));

    [HttpDelete("{vaultId:int}/executor")]
    public async Task<ActionResult<VaultExecutorDto>> RevokeExecutor(int vaultId, CancellationToken ct)
        => Ok(await _executors.RevokeAsync(vaultId, ct));
}
