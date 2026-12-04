using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Beneficiary;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Beneficiary;

/// <summary>
/// Email-OTP step-up for Beneficiaries. The code is an <see cref="OtpPurpose.BeneficiaryStepUp"/> challenge (hash only). A successful
/// verification is recorded as an audit entry (<see cref="AuditActions.BeneficiaryStepUpVerified"/>), which doubles as the "step-up
/// session": it is valid for <see cref="OtpOptions.StepUpValidMinutes"/> from that entry. No schema of its own is needed.
/// </summary>
public sealed class BeneficiaryStepUpService : IBeneficiaryStepUpService
{
    private readonly IUserRepository _users;
    private readonly IOtpChallengeRepository _challenges;
    private readonly IBeneficiaryAccessRepository _access;
    private readonly IOtpService _otp;
    private readonly INotificationService _notifications;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly OtpOptions _options;

    public BeneficiaryStepUpService(
        IUserRepository users,
        IOtpChallengeRepository challenges,
        IBeneficiaryAccessRepository access,
        IOtpService otp,
        INotificationService notifications,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<OtpOptions> options)
    {
        _users = users;
        _challenges = challenges;
        _access = access;
        _otp = otp;
        _notifications = notifications;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _options = options.Value;
    }

    public async Task<StepUpChallengeDto> RequestAsync(CancellationToken ct = default)
    {
        var actorId = _currentUser.RequireUserId();

        var outcome = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _users.GetByIdWithRolesAsync(actorId, token) ?? throw new NotFoundException("User account not found.");
            var now = _clock.UtcNow;

            if (await _otp.HasLiveCodeInCooldownAsync(actorId, OtpPurpose.BeneficiaryStepUp, now, token)
                && await _challenges.GetLatestUnconsumedAsync(actorId, OtpPurpose.BeneficiaryStepUp, token) is { } live)
            {
                return (live.OtpChallengeId, live.ExpiresAt, Email: (EmailMessage?)null);
            }

            var code = await _otp.IssueAsync(actorId, OtpPurpose.BeneficiaryStepUp, now, token);
            await _tx.SaveChangesAsync(token); // assigns the challenge id
            var challenge = await _challenges.GetLatestUnconsumedAsync(actorId, OtpPurpose.BeneficiaryStepUp, token)
                ?? throw new DataStoreException();

            var email = _notifications.CreateEmail(
                user.Email,
                "Your DigitalVault inheritance access code",
                $"Your verification code to view your inheritance is {code}. It expires in {_options.ExpiryMinutes} minute(s). " +
                "If you did not request this, secure your account immediately.");
            return (challenge.OtpChallengeId, challenge.ExpiresAt, Email: (EmailMessage?)email);
        }, IsolationLevel.ReadCommitted, ct));

        if (outcome.Email is not null)
        {
            _emailDispatcher.Enqueue(outcome.Email);
        }

        return new StepUpChallengeDto(outcome.Item1, outcome.Item2);
    }

    public async Task<StepUpVerifyResponse> VerifyAsync(StepUpVerifyRequest request, CancellationToken ct = default)
    {
        var actorId = _currentUser.RequireUserId();

        // A wrong code is not an exception inside the transaction, so the attempt counter is committed before we answer 400.
        var validUntil = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var now = _clock.UtcNow;
            var latest = await _challenges.GetLatestUnconsumedAsync(actorId, OtpPurpose.BeneficiaryStepUp, token);
            var ok = latest is not null
                && latest.OtpChallengeId == request.ChallengeId
                && await _otp.VerifyAsync(actorId, OtpPurpose.BeneficiaryStepUp, request.Code.Trim(), now, token);

            _audit.Record(AuditActions.BeneficiaryStepUpVerified, actorId, ok);
            return ok ? (DateTime?)now.AddMinutes(_options.StepUpValidMinutes) : null;
        }, IsolationLevel.ReadCommitted, ct));

        return validUntil is { } until
            ? new StepUpVerifyResponse(until)
            : throw new ValidationException("The verification code is invalid or has expired.", code: "INVALID_OTP");
    }

    public async Task EnsureValidAsync(int userId, CancellationToken ct = default)
    {
        var verifiedAt = await _access.GetLatestSuccessfulAuditTimeAsync(userId, AuditActions.BeneficiaryStepUpVerified, ct);
        if (verifiedAt is null || verifiedAt.Value.AddMinutes(_options.StepUpValidMinutes) <= _clock.UtcNow)
        {
            throw new ForbiddenException("Step-up verification is required.", "STEP_UP_REQUIRED");
        }
    }
}
