using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Assets;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.API.Controllers;

/// <summary>Assets (and their allocations) inside one of the Owner's vaults. An asset outside that vault, or not owned, answers 404.</summary>
[ApiController]
[Route("api/v1/vaults/{vaultId:int}/assets")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class AssetsController : ControllerBase
{
    private readonly IAssetService _assets;
    private readonly IAllocationService _allocations;

    public AssetsController(IAssetService assets, IAllocationService allocations)
    {
        _assets = assets;
        _allocations = allocations;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<AssetSummaryDto>>> List(int vaultId, [FromQuery] PagingQuery query, CancellationToken ct)
        => Ok(await _assets.ListAsync(vaultId, query.Page, query.PageSize, ct));

    [HttpPost]
    public async Task<ActionResult<AssetDetailDto>> Create(int vaultId, CreateAssetRequest request, CancellationToken ct)
    {
        var asset = await _assets.CreateAsync(vaultId, request, ct);
        return CreatedAtAction(nameof(Get), new { vaultId, assetId = asset.Id }, asset);
    }

    [HttpGet("{assetId:int}")]
    public async Task<ActionResult<AssetDetailDto>> Get(int vaultId, int assetId, CancellationToken ct)
    {
        var asset = await _assets.GetAsync(vaultId, assetId, ct);
        Response.Headers.CacheControl = "no-store"; // contains decrypted handover instructions
        return Ok(asset);
    }

    [HttpPut("{assetId:int}")]
    public async Task<ActionResult<AssetDetailDto>> Update(int vaultId, int assetId, UpdateAssetRequest request, CancellationToken ct)
    {
        var asset = await _assets.UpdateAsync(vaultId, assetId, request, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(asset);
    }

    /// <summary>Sets or clears (null/empty) the asset's handover instructions; returns the updated detail.</summary>
    [HttpPut("{assetId:int}/handover-instructions")]
    public async Task<ActionResult<AssetDetailDto>> UpdateHandoverInstructions(int vaultId, int assetId, UpdateHandoverInstructionsRequest request, CancellationToken ct)
    {
        var asset = await _assets.UpdateHandoverInstructionsAsync(vaultId, assetId, request, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(asset);
    }

    [HttpDelete("{assetId:int}")]
    public async Task<IActionResult> Delete(int vaultId, int assetId, CancellationToken ct)
    {
        await _assets.DeleteAsync(vaultId, assetId, ct);
        return NoContent();
    }

    /// <summary>Decrypted secret of the asset (audited). Never cached.</summary>
    [HttpGet("{assetId:int}/secret")]
    public async Task<ActionResult<AssetSecretDto>> GetSecret(int vaultId, int assetId, CancellationToken ct)
    {
        var secret = await _assets.GetSecretAsync(vaultId, assetId, ct);
        Response.Headers.CacheControl = "no-store";
        return Ok(secret);
    }

    [HttpPost("{assetId:int}/allocations")]
    public async Task<ActionResult<AllocationDto>> CreateAllocation(int vaultId, int assetId, AllocationRequest request, CancellationToken ct)
    {
        var allocation = await _allocations.CreateAsync(vaultId, assetId, request, ct);
        return StatusCode(StatusCodes.Status201Created, allocation);
    }
}
