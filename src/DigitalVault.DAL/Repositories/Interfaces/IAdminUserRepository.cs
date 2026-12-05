using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;

namespace DigitalVault.DAL.Repositories.Interfaces;

public sealed record AdminUserRow(
    int UserId,
    string FullName,
    string Email,
    string? Phone,
    UserStatus Status,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    IReadOnlyList<string> Roles,
    bool HasPassword,
    bool TwoFactorEnabled,
    ProfessionalProfile? ProfessionalProfile);

public interface IAdminUserRepository
{
    Task<PagedRows<AdminUserRow>> ListUsersAsync(
        string? role, UserStatus? status, string? search, int page, int pageSize, CancellationToken ct = default);

    Task<AdminUserRow?> GetUserDetailAsync(int userId, CancellationToken ct = default);

    Task<User?> GetUserForAdminUpdateAsync(int userId, CancellationToken ct = default);

    Task<IReadOnlyList<Role>> GetRolesByNamesAsync(IReadOnlyCollection<string> roleNames, CancellationToken ct = default);

    void AddUser(User user);

    void AddProfessionalProfile(ProfessionalProfile profile);
}
