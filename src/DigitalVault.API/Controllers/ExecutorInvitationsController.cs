using DigitalVault.API.Authorization;
using DigitalVault.BLL.DTOs.Invitations;
using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DigitalVault.API.Controllers;

/// <summary>The Owner invites an ordinary user as executor of one of their vaults, by email. Someone else's vault answers 404.</summary>
[ApiController]
[Route("api/v1/vaults/{vaultId:int}/executor-invitations")]
[Authorize(Policy = Policies.RequireOwner)]
public sealed class ExecutorInvitationsController : ControllerBase
{
    private readonly IInvitationService _invitations;

    public ExecutorInvitationsController(IInvitationService invitations)
    {
        _invitations = invitations;
    }

    /// <summary>Sends the invitation; a Pending one is replaced (revoked). The answer never says whether the email has an account.</summary>
    [HttpPost]
    [EnableRateLimiting("sensitive")]
    public async Task<ActionResult<ExecutorInvitationDto>> Invite(int vaultId, InviteExecutorRequest request, CancellationToken ct)
    {
        var dto = await _invitations.InviteExecutorAsync(vaultId, request, ct);
        return StatusCode(StatusCodes.Status201Created, dto);
    }

    [HttpDelete("{invitationId:int}")]
    public async Task<IActionResult> Revoke(int vaultId, int invitationId, CancellationToken ct)
    {
        await _invitations.RevokeExecutorInvitationAsync(vaultId, invitationId, ct);
        return NoContent();
    }
}
