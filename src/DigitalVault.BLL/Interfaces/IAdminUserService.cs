using DigitalVault.BLL.DTOs.Admin;
using DigitalVault.BLL.DTOs.Common;

namespace DigitalVault.BLL.Interfaces;

public interface IAdminUserService
{
    Task<PagedResult<AdminUserSummaryDto>> ListUsersAsync(
        string? role, string? status, string? search, int page, int pageSize, CancellationToken ct = default);

    Task<AdminUserDetailDto> GetUserAsync(int userId, CancellationToken ct = default);

    Task<AdminUserDetailDto> CreateUserAsync(CreateAdminUserRequest request, CancellationToken ct = default);

    Task<AdminUserDetailDto> UpdateUserAsync(int userId, UpdateAdminUserRequest request, CancellationToken ct = default);

    Task DeleteUserAsync(int userId, CancellationToken ct = default);

    Task ResetUserPasswordAsync(int userId, CancellationToken ct = default);

    Task<AdminUserDetailDto> UpdateRolesAsync(int userId, UpdateUserRolesRequest request, CancellationToken ct = default);

    Task<AdminUserDetailDto> LockUserAsync(int userId, LockUserRequest request, CancellationToken ct = default);

    Task<AdminUserDetailDto> UnlockUserAsync(int userId, CancellationToken ct = default);

    Task<ProfessionalProfileDto> UpdateProfessionalProfileAsync(
        int userId, UpdateProfessionalProfileRequest request, CancellationToken ct = default);
}
