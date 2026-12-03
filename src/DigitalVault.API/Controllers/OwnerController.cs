using DigitalVault.API.Authorization;
using DigitalVault.BLL.DTOs.Owner;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

[ApiController]
[Route("api/v1/owner")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class OwnerController : ControllerBase
{
    private readonly IOwnerHandoverService _ownerHandover;

    public OwnerController(IOwnerHandoverService ownerHandover)
    {
        _ownerHandover = ownerHandover;
    }

    [HttpPost("step-up/request")]
    [EnableRateLimiting("otp")]
    public async Task<ActionResult<RequestStepUpResponse>> RequestStepUp(CancellationToken ct)
        => Ok(await _ownerHandover.RequestHaltStepUpAsync(ct));

    [HttpPost("handover-cases/{caseId:int}/halt")]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<HaltCaseResultDto>> HaltCase(
        int caseId, HaltCaseRequest request, CancellationToken ct)
        => Ok(await _ownerHandover.HaltCaseAsync(caseId, request, ct));
}
