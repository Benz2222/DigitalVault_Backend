using System.ComponentModel.DataAnnotations;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.DTOs.Account;
using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.BLL.Security;
using FluentValidation;

namespace DigitalVault.API.Validators;

internal static class ValidationRules
{
    public static IRuleBuilderOptions<T, string> ValidEmail<T>(this IRuleBuilderInitial<T, string> rule)
        => rule.Cascade(CascadeMode.Stop)
            .NotEmpty()
            .MaximumLength(EmailNormalizer.MaxLength)
            .Must(e => new EmailAddressAttribute().IsValid(e.Trim())).WithMessage("'{PropertyName}' must be a valid email address.");

    /// <summary>Rules for a NEW password (register, later reset/change). Never use this for login.</summary>
    public static IRuleBuilderOptionsConditions<T, string> NewPassword<T>(this IRuleBuilder<T, string> rule)
        => rule.Custom((password, context) =>
        {
            foreach (var error in PasswordPolicy.Validate(password))
            {
                context.AddFailure(error);
            }
        });
}

public sealed class RegisterRequestValidator : AbstractValidator<RegisterRequest>
{
    public RegisterRequestValidator()
    {
        RuleFor(x => x.FullName).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(n => n.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(100);
        RuleFor(x => x.Email).ValidEmail();
        RuleFor(x => x.Password).NewPassword();
    }
}

public sealed class VerifyEmailRequestValidator : AbstractValidator<VerifyEmailRequest>
{
    public VerifyEmailRequestValidator()
    {
        RuleFor(x => x.Email).ValidEmail();
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[0-9]{6}$").WithMessage("'{PropertyName}' must be a 6-digit code.");
    }
}

public sealed class ResendVerificationRequestValidator : AbstractValidator<ResendVerificationRequest>
{
    public ResendVerificationRequestValidator()
    {
        RuleFor(x => x.Email).ValidEmail();
    }
}

/// <summary>Login deliberately does not apply the new-password minimum: a short wrong password must be a plain 401.</summary>
public sealed class LoginRequestValidator : AbstractValidator<LoginRequest>
{
    public LoginRequestValidator()
    {
        RuleFor(x => x.Email).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(EmailNormalizer.MaxLength);
        RuleFor(x => x.Password).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(PasswordPolicy.MaxLength);
    }
}

public sealed class RefreshTokenRequestValidator : AbstractValidator<RefreshTokenRequest>
{
    public RefreshTokenRequestValidator()
    {
        RuleFor(x => x.RefreshToken).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(512);
    }
}

public sealed class ForgotPasswordRequestValidator : AbstractValidator<ForgotPasswordRequest>
{
    public ForgotPasswordRequestValidator()
    {
        RuleFor(x => x.Email).ValidEmail();
    }
}

public sealed class ResetPasswordRequestValidator : AbstractValidator<ResetPasswordRequest>
{
    public ResetPasswordRequestValidator()
    {
        RuleFor(x => x.Email).ValidEmail();
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[0-9]{6}$").WithMessage("'{PropertyName}' must be a 6-digit code.");
        RuleFor(x => x.NewPassword).NewPassword();
    }
}

public sealed class TwoFactorVerifyRequestValidator : AbstractValidator<TwoFactorVerifyRequest>
{
    public TwoFactorVerifyRequestValidator()
    {
        RuleFor(x => x.ChallengeId).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(32);
    }
}

public sealed class TwoFactorResendRequestValidator : AbstractValidator<TwoFactorResendRequest>
{
    public TwoFactorResendRequestValidator()
    {
        RuleFor(x => x.ChallengeId).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(128);
    }
}

public sealed class GoogleLoginRequestValidator : AbstractValidator<GoogleLoginRequest>
{
    public GoogleLoginRequestValidator()
    {
        RuleFor(x => x.IdToken).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(8192);
    }
}

public sealed class UpdateProfileRequestValidator : AbstractValidator<UpdateProfileRequest>
{
    public UpdateProfileRequestValidator()
    {
        RuleFor(x => x.FullName).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Must(n => n.Trim().Length > 0).WithMessage("'{PropertyName}' must not be empty.")
            .MaximumLength(100);
        RuleFor(x => x.Phone).MaximumLength(20);
    }
}

public sealed class ChangePasswordRequestValidator : AbstractValidator<ChangePasswordRequest>
{
    public ChangePasswordRequestValidator()
    {
        RuleFor(x => x.CurrentPassword).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(PasswordPolicy.MaxLength);
        RuleFor(x => x.NewPassword).NewPassword();
    }
}

public sealed class SetPasswordRequestValidator : AbstractValidator<SetPasswordRequest>
{
    public SetPasswordRequestValidator()
    {
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[0-9]{6}$").WithMessage("'{PropertyName}' must be a 6-digit code.");
        RuleFor(x => x.NewPassword).NewPassword();
    }
}

public sealed class TotpSetupRequestValidator : AbstractValidator<TotpSetupRequest>
{
    public TotpSetupRequestValidator()
    {
        RuleFor(x => x.Password).MaximumLength(PasswordPolicy.MaxLength);
    }
}

public sealed class TwoFactorEnableRequestValidator : AbstractValidator<TwoFactorEnableRequest>
{
    public TwoFactorEnableRequestValidator()
    {
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop)
            .NotEmpty()
            .Matches("^[0-9]{6}$").WithMessage("'{PropertyName}' must be a 6-digit code.");
    }
}

public sealed class DisableTwoFactorRequestValidator : AbstractValidator<DisableTwoFactorRequest>
{
    public DisableTwoFactorRequestValidator()
    {
        RuleFor(x => x.Password).MaximumLength(PasswordPolicy.MaxLength);
        RuleFor(x => x.Code).Cascade(CascadeMode.Stop).NotEmpty().MaximumLength(32);
    }
}
