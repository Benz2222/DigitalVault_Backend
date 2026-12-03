using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

/// <summary>Read-only credential data needed to verify a password before any state is changed.</summary>
public sealed record UserCredentials(int UserId, string PasswordHash);

/// <summary>Minimal read-only view used to validate an access token on every request.</summary>
public sealed record UserAuthSnapshot(int UserId, UserStatus Status, Guid SecurityStamp, IReadOnlyList<string> Roles, bool SessionLive);

public interface IUserRepository
{
    Task<bool> EmailExistsAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary>Tracked user (no navigations loaded).</summary>
    Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary>Tracked user with Authentication and Roles loaded.</summary>
    Task<User?> GetByEmailForLoginAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary>Tracked user with Roles loaded (so a role can be added).</summary>
    Task<User?> GetByEmailWithRolesAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary>Untracked user with Roles loaded.</summary>
    Task<User?> GetByIdWithRolesAsync(int userId, CancellationToken ct = default);

    /// <summary>Untracked credentials (no entity is attached to the change tracker).</summary>
    Task<UserCredentials?> GetCredentialsByEmailAsync(string normalizedEmail, CancellationToken ct = default);

    /// <summary><c>SessionLive</c>: the refresh-token family has an unrevoked, unexpired token at <paramref name="now"/>.</summary>
    Task<UserAuthSnapshot?> GetAuthSnapshotAsync(int userId, Guid sessionId, DateTime now, CancellationToken ct = default);

    Task<bool> HasEnabledTwoFactorAsync(int userId, CancellationToken ct = default);

    /// <summary>Untracked password hash of the user, or null when the account has no password.</summary>
    Task<UserCredentials?> GetCredentialsByIdAsync(int userId, CancellationToken ct = default);

    /// <summary>Tracked user with Authentication and Roles loaded.</summary>
    Task<User?> GetByIdForUpdateAsync(int userId, CancellationToken ct = default);

    /// <summary>Removes the password row of a user (the account has no password afterwards).</summary>
    void RemoveAuthentication(Authentication authentication);

    Task<Role?> GetRoleByNameAsync(string roleName, CancellationToken ct = default);

    void Add(User user);
}
