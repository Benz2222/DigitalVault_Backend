using System.Data;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.DAL.Repositories.Interfaces;
using Microsoft.Extensions.Options;

namespace DigitalVault.BLL.Services.Admin;

public sealed class AdminUserService : IAdminUserService
{
    private const string DuplicateDataCode = "DUPLICATE_DATA";

    private static readonly HashSet<string> ProvisionableRoles = new(StringComparer.Ordinal)
    {
        RoleNames.Executor,
        RoleNames.LegalVerifier,
        RoleNames.Admin,
    };

    private static readonly Dictionary<string, string> CanonicalRoles =
        RoleNames.All.ToDictionary(r => r, r => r, StringComparer.OrdinalIgnoreCase);

    private readonly IAdminUserRepository _adminUsers;
    private readonly IUserRepository _users;
    private readonly IOtpService _otp;
    private readonly SessionIssuer _sessions;
    private readonly IAuditService _audit;
    private readonly ITransactionManager _tx;
    private readonly IEmailDispatcher _emailDispatcher;
    private readonly ICurrentUser _currentUser;
    private readonly IClock _clock;
    private readonly HandoverOptions _handoverOptions;
    private readonly IRuntimePolicyProvider? _policies;

    public AdminUserService(
        IAdminUserRepository adminUsers,
        IUserRepository users,
        IOtpService otp,
        SessionIssuer sessions,
        IAuditService audit,
        ITransactionManager tx,
        IEmailDispatcher emailDispatcher,
        ICurrentUser currentUser,
        IClock clock,
        IOptions<HandoverOptions> handoverOptions,
        IRuntimePolicyProvider? policies = null)
    {
        _adminUsers = adminUsers;
        _users = users;
        _otp = otp;
        _sessions = sessions;
        _audit = audit;
        _tx = tx;
        _emailDispatcher = emailDispatcher;
        _currentUser = currentUser;
        _clock = clock;
        _handoverOptions = handoverOptions.Value;
        _policies = policies;
    }

    public async Task<PagedResult<AdminUserSummaryDto>> ListUsersAsync(
        string? role, string? status, string? search, int page, int pageSize, CancellationToken ct = default)
    {
        string? canonicalRole = null;
        if (!string.IsNullOrWhiteSpace(role))
        {
            if (!CanonicalRoles.TryGetValue(role.Trim(), out canonicalRole))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["role"] = ["Unknown role."] });
            }
        }

        UserStatus? parsedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            var trimmed = status.Trim();
            if (int.TryParse(trimmed, out _)
                || !Enum.TryParse<UserStatus>(trimmed, ignoreCase: true, out var parsed)
                || !Enum.IsDefined(parsed))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["status"] = ["Invalid user status."] });
            }

            parsedStatus = parsed;
        }

        var safePage = page < 1 ? 1 : page;
        var safeSize = pageSize < 1 ? 20 : pageSize > 100 ? 100 : pageSize;

        var rows = await _adminUsers.ListUsersAsync(canonicalRole, parsedStatus, search, safePage, safeSize, ct);
        var items = rows.Items.Select(MapSummary).ToList();
        return new PagedResult<AdminUserSummaryDto>(items, safePage, safeSize, rows.TotalCount);
    }

    public async Task<AdminUserDetailDto> GetUserAsync(int userId, CancellationToken ct = default)
    {
        var row = await _adminUsers.GetUserDetailAsync(userId, ct)
            ?? throw new NotFoundException("User account not found.");
        return MapDetail(row);
    }

    public async Task<AdminUserDetailDto> CreateUserAsync(CreateAdminUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var rawRole = (request.Role ?? string.Empty).Trim();

        var errors = new Dictionary<string, string[]>();
        var (fullName, email) = ValidateNameAndEmail(request.FullName, request.Email, errors);

        if (!CanonicalRoles.TryGetValue(rawRole, out var canonicalRole) || !ProvisionableRoles.Contains(canonicalRole))
        {
            errors["role"] = ["Role must be Executor, LegalVerifier, or Admin."];
        }

        if (request.Profile is not null && request.Profile.MaxActiveCases is < 1 or > 100)
        {
            errors["profile.maxActiveCases"] = ["MaxActiveCases must be between 1 and 100."];
        }

        if (errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.", errors);
        }

        (AdminUserDetailDto Detail, EmailMessage Mail) created;
        try
        {
            created = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
            {
                if (await _users.EmailExistsAsync(email, token))
                {
                    throw new ConflictException("An account with this email already exists.", "EMAIL_ALREADY_EXISTS");
                }

                var roleEntity = await _users.GetRoleByNameAsync(canonicalRole!, token)
                    ?? throw new InvalidOperationException($"Role '{canonicalRole}' is not seeded.");

                var now = _clock.UtcNow;
                var user = new User
                {
                    FullName = fullName,
                    Email = email,
                    Status = UserStatus.Active,
                    SecurityStamp = Guid.NewGuid(),
                };
                user.Roles.Add(roleEntity);
                _adminUsers.AddUser(user);
                await _tx.SaveChangesAsync(token);

                ProfessionalProfile? profile = null;
                if (canonicalRole is RoleNames.Executor or RoleNames.LegalVerifier)
                {
                    var profession = canonicalRole == RoleNames.Executor
                        ? ProfessionalType.Executor
                        : ProfessionalType.LegalVerifier;

                    var defaultCap = request.Profile is null
                        ? (_policies is not null
                            ? (profession == ProfessionalType.Executor
                                ? (await _policies.GetHandoverPolicyAsync(token)).ExecutorMaxActiveCases
                                : (await _policies.GetHandoverPolicyAsync(token)).LegalMaxActiveCases)
                            : (profession == ProfessionalType.Executor
                                ? _handoverOptions.ExecutorMaxActiveCases
                                : _handoverOptions.LegalMaxActiveCases))
                        : 0;

                    profile = new ProfessionalProfile
                    {
                        UserId = user.UserId,
                        ProfessionType = profession,
                        MaxActiveCases = request.Profile?.MaxActiveCases ?? Math.Max(1, defaultCap),
                        IsAcceptingCases = request.Profile?.IsAcceptingCases ?? true,
                        LicenseNumber = TextUtil.TruncateOrNull(request.Profile?.LicenseNumber?.Trim(), 100),
                        Organization = TextUtil.TruncateOrNull(request.Profile?.Organization?.Trim(), 150),
                        VerifiedAt = now,
                        VerifiedBy = actorId,
                    };
                    _adminUsers.AddProfessionalProfile(profile);
                    user.ProfessionalProfile = profile;
                }

                var setupCode = await _otp.IssueAsync(user.UserId, OtpPurpose.PasswordReset, now, token);
                _audit.Record(AuditActions.AdminUserCreated, actorId, AuditResults.Success, "User", user.UserId);
                await _tx.SaveChangesAsync(token);

                var detail = new AdminUserDetailDto(
                    user.UserId,
                    user.FullName,
                    user.Email,
                    user.Phone,
                    user.Status.ToString(),
                    [canonicalRole!],
                    HasPassword: false,
                    TwoFactorEnabled: false,
                    user.CreatedAt,
                    user.UpdatedAt,
                    profile is null ? null : MapProfile(profile));

                return (detail, Mails.AdminAccountCreated(user.Email, canonicalRole!, setupCode));
            }, IsolationLevel.Serializable, ct));
        }
        catch (ConflictException ex) when (ex.Code == DuplicateDataCode)
        {
            throw new ConflictException("An account with this email already exists.", "EMAIL_ALREADY_EXISTS", ex);
        }

        _emailDispatcher.Enqueue(created.Mail);
        return created.Detail;
    }

    public async Task<AdminUserDetailDto> UpdateUserAsync(
        int userId, UpdateAdminUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        var errors = new Dictionary<string, string[]>();
        var (fullName, email) = ValidateNameAndEmail(request.FullName, request.Email, errors);
        if (errors.Count > 0)
        {
            throw new ValidationException("One or more validation errors occurred.", errors);
        }

        try
        {
            await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
            {
                var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                    ?? throw new NotFoundException("User account not found.");

                var emailChanged = !string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase);
                if (emailChanged)
                {
                    if (await _users.EmailExistsAsync(email, token))
                    {
                        throw new ConflictException("An account with this email already exists.", "EMAIL_ALREADY_EXISTS");
                    }

                    var now = _clock.UtcNow;
                    user.Email = email;
                    user.SecurityStamp = Guid.NewGuid();
                    await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.AdminRevoked, now, token);
                }

                user.FullName = fullName;
                _audit.Record(AuditActions.AdminUserUpdated, actorId, AuditResults.Success, "User", userId);
                await _tx.SaveChangesAsync(token);
                return true;
            }, IsolationLevel.Serializable, ct));
        }
        catch (ConflictException ex) when (ex.Code == DuplicateDataCode)
        {
            throw new ConflictException("An account with this email already exists.", "EMAIL_ALREADY_EXISTS", ex);
        }

        return await GetUserAsync(userId, ct);
    }

    public async Task DeleteUserAsync(int userId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();
        if (userId == actorId)
        {
            throw new BusinessRuleException("An administrator cannot delete their own account.", "CANNOT_DELETE_SELF");
        }

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");

            if (user.Status == UserStatus.Disabled)
            {
                return true;
            }

            var now = _clock.UtcNow;
            user.Status = UserStatus.Disabled;
            user.SecurityStamp = Guid.NewGuid();
            if (user.ProfessionalProfile is not null)
            {
                user.ProfessionalProfile.IsAcceptingCases = false;
            }

            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.AdminRevoked, now, token);
            _audit.Record(AuditActions.AdminUserDeleted, actorId, AuditResults.Success, "User", userId);
            await _tx.SaveChangesAsync(token);
            return true;
        }, IsolationLevel.Serializable, ct));
    }

    public async Task ResetUserPasswordAsync(int userId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        var mail = await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");

            if (user.Status != UserStatus.Active)
            {
                throw new ConflictException(
                    "Password reset can only be sent for active user accounts.",
                    "USER_NOT_ACTIVE");
            }

            var now = _clock.UtcNow;
            var resetCode = await _otp.IssueAsync(user.UserId, OtpPurpose.PasswordReset, now, token);
            _audit.Record(AuditActions.AdminPasswordResetRequested, actorId, AuditResults.Success, "User", user.UserId);
            await _tx.SaveChangesAsync(token);

            return Mails.PasswordResetCode(user.Email, resetCode);
        }, IsolationLevel.Serializable, ct));

        _emailDispatcher.Enqueue(mail);
    }

    private static (string FullName, string Email) ValidateNameAndEmail(
        string? rawName, string? rawEmail, Dictionary<string, string[]> errors)
    {
        var fullName = (rawName ?? string.Empty).Trim();
        var email = EmailNormalizer.Normalize(rawEmail);

        if (fullName.Length is 0 or > 100)
        {
            errors["fullName"] = ["Full name is required (max 100 characters)."];
        }

        if (!EmailNormalizer.IsPlausible(email))
        {
            errors["email"] = ["A valid email address (max 150 characters) is required."];
        }

        return (fullName, email);
    }

    public async Task<AdminUserDetailDto> UpdateRolesAsync(
        int userId, UpdateUserRolesRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();

        var resolvedRoles = new List<string>();
        foreach (var raw in request.Roles ?? [])
        {
            var trimmed = (raw ?? string.Empty).Trim();
            if (!CanonicalRoles.TryGetValue(trimmed, out var canonical))
            {
                throw new ValidationException(
                    "One or more validation errors occurred.",
                    new Dictionary<string, string[]> { ["roles"] = [$"Role '{trimmed}' is invalid."] });
            }

            if (!resolvedRoles.Contains(canonical, StringComparer.Ordinal))
            {
                resolvedRoles.Add(canonical);
            }
        }

        if (resolvedRoles.Count == 0)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["roles"] = ["At least one role is required."] });
        }

        if (userId == actorId && !resolvedRoles.Contains(RoleNames.Admin, StringComparer.Ordinal))
        {
            throw new BusinessRuleException(
                "An administrator cannot remove their own Admin role.",
                "CANNOT_REMOVE_OWN_ADMIN_ROLE");
        }

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");

            var roleEntities = await _adminUsers.GetRolesByNamesAsync(resolvedRoles, token);
            if (roleEntities.Count != resolvedRoles.Count)
            {
                throw new InvalidOperationException("One or more system roles are not seeded.");
            }

            user.Roles.Clear();
            foreach (var roleEntity in roleEntities)
            {
                user.Roles.Add(roleEntity);
            }

            var now = _clock.UtcNow;
            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.AdminRevoked, now, token);
            _audit.Record(AuditActions.AdminRolesChanged, actorId, AuditResults.Success, "User", userId);
            await _tx.SaveChangesAsync(token);
            return true;
        }, IsolationLevel.Serializable, ct));

        return await GetUserAsync(userId, ct);
    }

    public async Task<AdminUserDetailDto> LockUserAsync(
        int userId, LockUserRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();
        if (string.IsNullOrWhiteSpace(request.Reason))
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["reason"] = ["Reason is required."] });
        }

        if (userId == actorId)
        {
            throw new BusinessRuleException("An administrator cannot lock their own account.", "CANNOT_LOCK_SELF");
        }

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");

            var now = _clock.UtcNow;
            user.Status = UserStatus.Locked;
            user.SecurityStamp = Guid.NewGuid();
            await _sessions.RevokeAllAsync(userId, RefreshTokenRevokedReason.AdminRevoked, now, token);
            _audit.Record(AuditActions.AdminUserLocked, actorId, AuditResults.Success, "User", userId);
            await _tx.SaveChangesAsync(token);
            return true;
        }, IsolationLevel.Serializable, ct));

        return await GetUserAsync(userId, ct);
    }

    public async Task<AdminUserDetailDto> UnlockUserAsync(int userId, CancellationToken ct = default)
    {
        var actorId = RequireUserId();

        await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");

            if (user.Status != UserStatus.Locked)
            {
                throw new ConflictException(
                    "Only locked user accounts can be unlocked.",
                    "USER_NOT_LOCKED");
            }

            user.Status = UserStatus.Active;
            if (user.Authentication is not null)
            {
                Lockout.Reset(user.Authentication);
            }

            _audit.Record(AuditActions.AdminUserUnlocked, actorId, AuditResults.Success, "User", userId);
            await _tx.SaveChangesAsync(token);
            return true;
        }, IsolationLevel.Serializable, ct));

        return await GetUserAsync(userId, ct);
    }

    public async Task<ProfessionalProfileDto> UpdateProfessionalProfileAsync(
        int userId, UpdateProfessionalProfileRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actorId = RequireUserId();

        if (request.MaxActiveCases is < 1 or > 100)
        {
            throw new ValidationException(
                "One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["maxActiveCases"] = ["MaxActiveCases must be between 1 and 100."] });
        }

        return await ConcurrencyRetry.RunAsync(3, _ => _tx.ExecuteAsync(async token =>
        {
            var user = await _adminUsers.GetUserForAdminUpdateAsync(userId, token)
                ?? throw new NotFoundException("User account not found.");

            var hasExecutor = user.Roles.Any(r => r.RoleName == RoleNames.Executor);
            var hasVerifier = user.Roles.Any(r => r.RoleName == RoleNames.LegalVerifier);

            if (!hasExecutor && !hasVerifier)
            {
                throw new BusinessRuleException(
                    "Professional profile is only supported for Executor or LegalVerifier accounts.",
                    "INVALID_PROFESSIONAL_ROLE");
            }

            var now = _clock.UtcNow;
            var professionType = hasLegalOnlyOrPrefer(hasExecutor, hasVerifier);
            var license = TextUtil.TruncateOrNull(request.LicenseNumber?.Trim(), 100);
            var org = TextUtil.TruncateOrNull(request.Organization?.Trim(), 150);

            if (user.ProfessionalProfile is null)
            {
                var created = new ProfessionalProfile
                {
                    UserId = user.UserId,
                    ProfessionType = professionType,
                    MaxActiveCases = request.MaxActiveCases,
                    IsAcceptingCases = request.IsAcceptingCases,
                    LicenseNumber = license,
                    Organization = org,
                    VerifiedAt = now,
                    VerifiedBy = actorId,
                };
                _adminUsers.AddProfessionalProfile(created);
                user.ProfessionalProfile = created;
            }
            else
            {
                user.ProfessionalProfile.ProfessionType = professionType;
                user.ProfessionalProfile.MaxActiveCases = request.MaxActiveCases;
                user.ProfessionalProfile.IsAcceptingCases = request.IsAcceptingCases;
                user.ProfessionalProfile.LicenseNumber = license;
                user.ProfessionalProfile.Organization = org;
                user.ProfessionalProfile.VerifiedAt ??= now;
                user.ProfessionalProfile.VerifiedBy = actorId;
            }

            _audit.Record(AuditActions.AdminProfessionalProfileUpdated, actorId, AuditResults.Success, "User", user.UserId);
            await _tx.SaveChangesAsync(token);

            return MapProfile(user.ProfessionalProfile);
        }, IsolationLevel.Serializable, ct));

        static ProfessionalType hasLegalOnlyOrPrefer(bool hasExec, bool hasVer)
            => hasExec ? ProfessionalType.Executor : ProfessionalType.LegalVerifier;
    }

    private int RequireUserId()
        => _currentUser.UserId ?? throw new ForbiddenException("Authenticated user context is missing.");

    private static AdminUserSummaryDto MapSummary(AdminUserRow row)
        => new(
            row.UserId,
            row.FullName,
            row.Email,
            row.Status.ToString(),
            row.Roles,
            row.CreatedAt,
            row.ProfessionalProfile?.IsAcceptingCases ?? true,
            row.ProfessionalProfile?.MaxActiveCases);

    private static AdminUserDetailDto MapDetail(AdminUserRow row)
        => new(
            row.UserId,
            row.FullName,
            row.Email,
            row.Phone,
            row.Status.ToString(),
            row.Roles,
            row.HasPassword,
            row.TwoFactorEnabled,
            row.CreatedAt,
            row.UpdatedAt,
            row.ProfessionalProfile is null ? null : MapProfile(row.ProfessionalProfile));

    private static ProfessionalProfileDto MapProfile(ProfessionalProfile p)
        => new(
            p.ProfessionType.ToString(),
            p.MaxActiveCases,
            p.IsAcceptingCases,
            p.LicenseNumber,
            p.Organization,
            p.VerifiedAt,
            p.VerifiedBy);
}
