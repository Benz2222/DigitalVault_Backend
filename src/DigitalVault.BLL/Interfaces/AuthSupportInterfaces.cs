using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.Interfaces;

/// <summary>Per-request check of an access token against the database (user Active, security stamp, session still live, current roles).</summary>
public interface ITokenValidationService
{
    /// <summary>Returns the user's CURRENT role names, or null when the token must be rejected.</summary>
    Task<IReadOnlyList<string>?> ValidateAsync(int userId, Guid securityStamp, Guid sessionId, CancellationToken ct = default);
}

/// <summary>Writes audit entries into the caller's unit of work (the caller commits).</summary>
public interface IAuditService
{
    /// <param name="action">Stable action name such as <c>Auth.LoginSucceeded</c>.</param>
    /// <param name="userId">Actor (may be null when the actor is unknown).</param>
    /// <param name="success">Outcome stored as Success/Failure.</param>
    /// <param name="entityId">Id of the entity the action applies to, when relevant (a user id unless <paramref name="entityType"/> says otherwise).</param>
    /// <param name="entityType">Kind of entity (for example <c>Vault</c>, <c>Asset</c>); defaults to <c>User</c> when an entity id is given. Never put secrets here.</param>
    void Record(string action, int? userId, bool success, int? entityId = null, string? entityType = null);

    /// <param name="action">Stable action name such as <c>Handover.Opened</c>.</param>
    /// <param name="userId">Actor (may be null when the system/unknown).</param>
    /// <param name="result">Outcome stored as Success, Failure, or Denied.</param>
    /// <param name="entityType">Target entity type (e.g. Vault, HandoverRequest).</param>
    /// <param name="entityId">Target entity id.</param>
    void Record(string action, int? userId, string result, string? entityType, int? entityId);

    /// <summary>Same as the overload above with a short free-text <paramref name="details"/> (for example an Admin reason; never a secret). Implementations that do not store details ignore it.</summary>
    void Record(string action, int? userId, string result, string? entityType, int? entityId, string? details)
        => Record(action, userId, result, entityType, entityId);
}

public enum PasswordCheck
{
    Failed,
    Success,
    SuccessRehashNeeded,
}

public interface IPasswordService
{
    string Hash(string password);

    PasswordCheck Verify(string passwordHash, string password);

    /// <summary>Does the same work as <see cref="Verify"/> against a throw-away hash so unknown users cost the same time. Always fails.</summary>
    PasswordCheck VerifyDummy(string password);
}

/// <summary>One-time codes. Methods run inside the caller's transaction and never commit or throw for a wrong code.</summary>
public interface IOtpService
{
    /// <summary>Invalidates earlier unconsumed codes, stores a new challenge and returns the plain code (for the email only).</summary>
    Task<string> IssueAsync(int userId, OtpPurpose purpose, DateTime now, CancellationToken ct = default);

    /// <summary>True when the code is valid; a wrong code increments the attempt counter (persisted by the caller's commit).</summary>
    Task<bool> VerifyAsync(int userId, OtpPurpose purpose, string code, DateTime now, CancellationToken ct = default);

    /// <summary>True while the latest challenge is younger than the resend cooldown.</summary>
    Task<bool> IsInCooldownAsync(int userId, OtpPurpose purpose, DateTime now, CancellationToken ct = default);

    /// <summary>True when an unconsumed, unexpired code was issued within the resend cooldown (it can still be used).</summary>
    Task<bool> HasLiveCodeInCooldownAsync(int userId, OtpPurpose purpose, DateTime now, CancellationToken ct = default);

    /// <summary>Burns the same CPU as a real verification (used for unknown users).</summary>
    void DummyVerify(string code);
}

public sealed record AccessTokenResult(string Token, DateTime ExpiresAt);

public sealed record RefreshTokenMaterial(string RawToken, string TokenHash, DateTime ExpiresAt);

public interface ITokenService
{
    /// <param name="sessionId">Refresh-token family of the session; emitted as the <c>sid</c> claim.</param>
    AccessTokenResult CreateAccessToken(int userId, string email, Guid securityStamp, IEnumerable<string> roles, Guid sessionId, DateTime now);

    /// <summary>256-bit random token; only its SHA-256 hex hash may be stored.</summary>
    RefreshTokenMaterial CreateRefreshToken(DateTime now);

    string HashRefreshToken(string rawToken);
}

public sealed record EmailMessage(string ToAddress, string Subject, string TextBody);

/// <summary>Delivery can never succeed (bad address, SMTP 5xx): the dispatcher must not retry. The message carries no address.</summary>
public sealed class PermanentEmailFailureException : Exception
{
    public PermanentEmailFailureException(Exception inner)
        : base("The email cannot be delivered.", inner)
    {
    }
}

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);
}

/// <summary>
/// Hands mail to a background dispatcher and returns immediately, so response time never depends on the mail server
/// (no timing oracle for "does this account exist"). Delivery is best effort with limited retries.
/// </summary>
public interface IEmailDispatcher
{
    /// <summary>Queues the message; never throws and never blocks. A full queue drops the message (logged without content).</summary>
    void Enqueue(EmailMessage message);
}

/// <summary>AES-256-GCM encryption of small secrets under a versioned KEK, bound to a user and a purpose (AAD).</summary>
public interface IEncryptionService
{
    bool HasKeyVersion(int version);

    byte[] Encrypt(ReadOnlySpan<byte> plaintext, int userId, string purpose, int? kekVersion = null);

    /// <exception cref="System.Security.Cryptography.CryptographicException">Wrong key/version, wrong user or purpose, or tampered data.</exception>
    byte[] Decrypt(ReadOnlySpan<byte> envelope, int userId, string purpose);
}

public interface ITotpService
{
    /// <summary>160-bit random secret.</summary>
    byte[] GenerateSecret();

    string ToManualKey(byte[] secret);

    string BuildOtpauthUri(string accountName, byte[] secret);

    /// <summary>Accepts the previous, current and next 30-second step; a step at or before <paramref name="lastUsedStep"/> is a replay.</summary>
    bool TryVerify(byte[] secret, string code, DateTime now, long? lastUsedStep, out long matchedStep);
}

/// <summary>Verified claims of a Google ID token.</summary>
public sealed record GoogleIdentity(string Subject, string Email, bool EmailVerified, string? Name);

public interface IGoogleTokenValidator
{
    /// <summary>Validates signature, audience, issuer and expiry. Returns null for any invalid token. Never logs the token.</summary>
    Task<GoogleIdentity?> ValidateAsync(string idToken, CancellationToken ct = default);
}
