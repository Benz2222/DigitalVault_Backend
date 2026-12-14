using DigitalVault.BLL.DTOs.Invitations;
using FluentValidation;

namespace DigitalVault.API.Validators;

public sealed class InviteExecutorRequestValidator : AbstractValidator<InviteExecutorRequest>
{
    public InviteExecutorRequestValidator()
    {
        RuleFor(x => x.Email).ValidEmail();
    }
}

public sealed class LookupInvitationRequestValidator : AbstractValidator<LookupInvitationRequest>
{
    public LookupInvitationRequestValidator()
    {
        // The token is 32 random bytes in base64url (43 characters).
        RuleFor(x => x.Token).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(100);
    }
}
