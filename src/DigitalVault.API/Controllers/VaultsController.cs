using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.DTOs.Vaults;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ExecAssignmentDto = DigitalVault.BLL.DTOs.Executor.ExecutorAssignmentDto;
using ExecVaultExecutorDto = DigitalVault.BLL.DTOs.Executor.VaultExecutorDto;

namespace DigitalVault.API.Controllers;

/// <summary>The Owner's vaults. The owner is always the caller (from the token); other owners' vaults answer 404.</summary>
[ApiController]
[Route("api/v1/vaults")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class VaultsController : ControllerBase
{
    private readonly IVaultService _vaults;

    public VaultsController(IVaultService vaults)
    {
        _vaults = vaults;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<VaultDto>>> List([FromQuery] VaultListQuery query, CancellationToken ct)
        => Ok(await _vaults.ListAsync(query.Status, query.Page, query.PageSize, ct));

    [HttpPost]
    public async Task<ActionResult<VaultDto>> Create(CreateVaultRequest request, CancellationToken ct)
    {
        var vault = await _vaults.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { vaultId = vault.Id }, vault);
    }

    [HttpGet("{vaultId:int}")]
    public async Task<ActionResult<VaultDetailDto>> Get(int vaultId, CancellationToken ct)
    {
        var vault = await _vaults.GetAsync(vaultId, ct);
        Response.Headers.CacheControl = "no-store"; // contains decrypted handover instructions
        return Ok(vault);
    }

    [HttpPut("{vaultId:int}")]
    public async Task<ActionResult<VaultDetailDto>> Update(int vaultId, UpdateVaultRequest request, CancellationToken ct)
    {
        var vault = await _vaults.UpdateAsync(vaultId, request, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(vault);
    }

    /// <summary>Sets or clears (null/empty) the vault's handover instructions; returns the updated detail.</summary>
    [HttpPut("{vaultId:int}/handover-instructions")]
    public async Task<ActionResult<VaultDetailDto>> UpdateHandoverInstructions(int vaultId, UpdateHandoverInstructionsRequest request, CancellationToken ct)
    {
        var vault = await _vaults.UpdateHandoverInstructionsAsync(vaultId, request, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(vault);
    }

    /// <summary>Reference checklist (assets, 100% allocation, active beneficiaries, executor). Nothing is blocked by it.</summary>
    [HttpGet("{vaultId:int}/readiness")]
    public async Task<ActionResult<VaultReadinessDto>> Readiness(
        int vaultId, [FromServices] IOwnerOverviewService overview, CancellationToken ct)
        => Ok(await overview.GetReadinessAsync(vaultId, ct));

    /// <summary>The vault's current (Pending/Active) executor assignment or null, plus the history.</summary>
    [HttpGet("{vaultId:int}/executor")]
    public async Task<ActionResult<ExecVaultExecutorDto>> GetExecutor(
        int vaultId,
        [FromServices] IExecutorService executors,
        CancellationToken ct)
        => Ok(await executors.GetVaultExecutorAsync(vaultId, ct));

    [HttpPut("{vaultId:int}/executor")]
    public async Task<ActionResult<ExecAssignmentDto>> NominateExecutor(
        int vaultId,
        NominateExecutorRequest request,
        [FromServices] IExecutorService executors,
        CancellationToken ct)
        => Ok(await executors.NominateAsync(vaultId, request, ct));

    [HttpDelete("{vaultId:int}/executor")]
    public async Task<ActionResult<ExecVaultExecutorDto>> RevokeExecutor(
        int vaultId,
        [FromServices] IExecutorService executors,
        CancellationToken ct)
        => Ok(await executors.RevokeAsync(vaultId, ct));

    [HttpDelete("{vaultId:int}")]
    public async Task<IActionResult> Delete(int vaultId, CancellationToken ct)
    {
        await _vaults.DeleteAsync(vaultId, ct);
        return NoContent();
    }
}
