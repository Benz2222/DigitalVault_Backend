using DigitalVault.BLL.DTOs.Auth;
using DigitalVault.DAL.Entities;

namespace DigitalVault.BLL.Mapping;

internal static class UserMappings
{
    public static UserDto ToDto(this User user)
        => new(user.UserId, user.FullName, user.Email,
            user.Roles.Select(r => r.RoleName).OrderBy(r => r, StringComparer.Ordinal).ToList());
}
