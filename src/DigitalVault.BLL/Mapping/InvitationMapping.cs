using DigitalVault.BLL.DTOs.Invitations;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.Mapping;

internal static class InvitationMapping
{
    /// <summary>A Pending row past its expiry is shown (and treated) as Expired even before the job marks it.</summary>
    public static string EffectiveStatus(this Invitation invitation, DateTime now)
        => invitation.Status == InvitationStatus.Pending && invitation.ExpiresAt <= now
            ? nameof(InvitationStatus.Expired)
            : invitation.Status.ToString();

    public static ExecutorInvitationDto ToDto(this Invitation invitation, DateTime now)
        => new(invitation.InvitationId, invitation.Email, invitation.EffectiveStatus(now),
            invitation.CreatedAt, invitation.ExpiresAt, invitation.RespondedAt);

    /// <summary>"jane.doe@example.com" -> "j*******@example.com".</summary>
    public static string MaskEmail(string email)
    {
        var at = email.IndexOf('@');
        if (at <= 0)
        {
            return "***";
        }

        return email[0] + new string('*', Math.Min(at - 1, 8)) + email[at..];
    }
}
