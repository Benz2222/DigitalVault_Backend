using DigitalVault.API.Authorization;
using DigitalVault.API.Models;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Executor;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

/// <summary>Owner-only views: proof of life, vault access log, handover cases, eligible executors, and halt. The owner is always the caller (from the token).</summary>
[ApiController]
[Route("api/v1/owner")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class OwnerController : ControllerBase
{
    private readonly IProofOfLifeService _proofOfLife;
    private readonly IActivityService _activity;
    private readonly IOwnerHandoverService _handovers;

    public OwnerController(IProofOfLifeService proofOfLife, IActivityService activity, IOwnerHandoverService handovers)
    {
        _proofOfLife = proofOfLife;
        _activity = activity;
        _handovers = handovers;
    }

    /// <summary>Counts of vaults, assets, allocation state, executors, open handover cases, plus proof of life.</summary>
    [HttpGet("dashboard")]
    public async Task<ActionResult<OwnerDashboardDto>> Dashboard([FromServices] IOwnerOverviewService overview, CancellationToken ct)
        => Ok(await overview.GetDashboardAsync(ct));

    [HttpGet("proof-of-life")]
    public async Task<ActionResult<ProofOfLifeDto>> GetProofOfLife(CancellationToken ct)
        => Ok(await _proofOfLife.GetAsync(ct));

    [HttpPost("proof-of-life/confirm")]
    public async Task<ActionResult<ProofOfLifeDto>> ConfirmProofOfLife(CancellationToken ct)
        => Ok(await _proofOfLife.ConfirmAsync(ct));

    [HttpPut("proof-of-life/settings")]
    public async Task<ActionResult<ProofOfLifeDto>> UpdateProofOfLifeSettings(UpdateProofOfLifeSettingsRequest request, CancellationToken ct)
        => Ok(await _proofOfLife.UpdateSettingsAsync(request, ct));

    [HttpGet("vaults/{vaultId:int}/access-log")]
    public async Task<ActionResult<PagedResult<AccessLogEntryDto>>> AccessLog(int vaultId, [FromQuery] AccessLogQuery query, CancellationToken ct)
        => Ok(await _activity.GetVaultAccessLogAsync(vaultId, query.From, query.To, query.Page, query.PageSize, ct));

    [HttpGet("handover-cases")]
    public async Task<ActionResult<PagedResult<OwnerHandoverCaseDto>>> HandoverCases([FromQuery] PagingQuery query, CancellationToken ct)
        => Ok(await _handovers.ListCasesAsync(query.Page, query.PageSize, ct));

    [HttpGet("executors/eligible")]
    public async Task<ActionResult<PagedResult<EligibleExecutorDto>>> GetEligibleExecutors(
        [FromQuery] EligibleExecutorsQuery query,
        [FromServices] IExecutorService executors,
        CancellationToken ct)
        => Ok(await executors.GetEligibleExecutorsAsync(query.VaultId, query.Search, query.Page, query.PageSize, ct));

    [HttpPost("step-up/request")]
    [EnableRateLimiting("otp")]
    public async Task<ActionResult<RequestStepUpResponse>> RequestStepUp(
        [FromServices] IOwnerHaltService halt,
        CancellationToken ct)
        => Ok(await halt.RequestHaltStepUpAsync(ct));

    [HttpPost("handover-cases/{caseId:int}/halt")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<HaltCaseResultDto>> HaltCase(
        int caseId,
        HaltCaseRequest request,
        [FromServices] IOwnerHaltService halt,
        CancellationToken ct)
        => Ok(await halt.HaltCaseAsync(caseId, request, ct));
}
