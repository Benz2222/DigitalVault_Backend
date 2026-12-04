using DigitalVault.API.Authorization;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.Controllers;

/// <summary>Allocations across a whole vault of the Owner. An allocation outside that vault, or not owned, answers 404.</summary>
[ApiController]
[Route("api/v1/vaults/{vaultId:int}")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class AllocationsController : ControllerBase
{
    private readonly IAllocationService _allocations;

    public AllocationsController(IAllocationService allocations)
    {
        _allocations = allocations;
    }

    /// <summary>Every Active asset with its Active allocations and the total percentage.</summary>
    [HttpGet("allocations")]
    public async Task<ActionResult<VaultAllocationsDto>> List(int vaultId, CancellationToken ct)
        => Ok(await _allocations.ListAsync(vaultId, ct));

    [HttpPut("allocations/{allocationId:int}")]
    public async Task<ActionResult<AllocationDto>> Update(int vaultId, int allocationId, UpdateAllocationRequest request, CancellationToken ct)
        => Ok(await _allocations.UpdateAsync(vaultId, allocationId, request, ct));

    [HttpDelete("allocations/{allocationId:int}")]
    public async Task<IActionResult> Revoke(int vaultId, int allocationId, CancellationToken ct)
    {
        await _allocations.RevokeAsync(vaultId, allocationId, ct);
        return NoContent();
    }

    /// <summary>People with Active allocations in the vault. <c>beneficiaryId</c> is the user id.</summary>
    [HttpGet("beneficiaries")]
    public async Task<ActionResult<IReadOnlyList<VaultBeneficiaryDto>>> ListBeneficiaries(int vaultId, CancellationToken ct)
        => Ok(await _allocations.ListBeneficiariesAsync(vaultId, ct));

    /// <summary>Revokes every Active allocation of that person in the vault.</summary>
    [HttpDelete("beneficiaries/{beneficiaryId:int}")]
    public async Task<IActionResult> RemoveBeneficiary(int vaultId, int beneficiaryId, CancellationToken ct)
    {
        await _allocations.RemoveBeneficiaryAsync(vaultId, beneficiaryId, ct);
        return NoContent();
    }

    /// <summary>Adds one person to every Active asset of the vault (all or nothing).</summary>
    [HttpPost("beneficiary-allocations")]
    public async Task<ActionResult<IReadOnlyList<VaultAllocationCreatedDto>>> CreateForVault(int vaultId, AllocationRequest request, CancellationToken ct)
    {
        var created = await _allocations.CreateForVaultAsync(vaultId, request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }
}
