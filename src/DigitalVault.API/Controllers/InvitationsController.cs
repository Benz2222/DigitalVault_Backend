using DigitalVault.BLL.DTOs.Invitations;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

/// <summary>
/// Invitations as the invited person sees them. Answering is scoped to the signed-in user's email (another user's
/// invitation answers 404), so being signed in with the invited address is the proof and no token is needed.
/// </summary>
[ApiController]
[Route("api/v1/invitations")]
public sealed class InvitationsController : ControllerBase
{
    private readonly IInvitationService _invitations;

    public InvitationsController(IInvitationService invitations)
    {
        _invitations = invitations;
    }

    /// <summary>Lets the landing page show an invitation (from the email link) before the person signs in.</summary>
    [HttpPost("lookup")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<InvitationLookupDto>> Lookup(LookupInvitationRequest request, CancellationToken ct)
        => Ok(await _invitations.LookupAsync(request, ct));

    /// <summary>Pending, not expired invitations addressed to the signed-in user's email.</summary>
    [HttpGet]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<MyInvitationDto>>> ListMine(CancellationToken ct)
        => Ok(await _invitations.ListMineAsync(ct));

    [HttpPost("{invitationId:int}/accept")]
    [Authorize]
    public async Task<ActionResult<AcceptInvitationResultDto>> Accept(int invitationId, CancellationToken ct)
        => Ok(await _invitations.AcceptAsync(invitationId, ct));

    [HttpPost("{invitationId:int}/decline")]
    [Authorize]
    public async Task<ActionResult<DeclineInvitationResultDto>> Decline(int invitationId, CancellationToken ct)
        => Ok(await _invitations.DeclineAsync(invitationId, ct));
}
