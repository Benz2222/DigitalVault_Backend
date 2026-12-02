using DigitalVault.BLL.Interfaces;
using Microsoft.AspNetCore.Identity;

namespace DigitalVault.BLL.Security;

/// <summary>PBKDF2 hashing through <see cref="PasswordHasher{TUser}"/>.</summary>
public sealed class PasswordService : IPasswordService
{
    private sealed class Subject;

    private readonly PasswordHasher<Subject> _hasher = new();
    private readonly Lazy<string> _dummyHash;

    public PasswordService()
    {
        _dummyHash = new Lazy<string>(() => _hasher.HashPassword(new Subject(), Convert.ToBase64String(Guid.NewGuid().ToByteArray())));
    }

    public string Hash(string password) => _hasher.HashPassword(new Subject(), password);

    public PasswordCheck Verify(string passwordHash, string password)
        => _hasher.VerifyHashedPassword(new Subject(), passwordHash, password) switch
        {
            PasswordVerificationResult.Success => PasswordCheck.Success,
            PasswordVerificationResult.SuccessRehashNeeded => PasswordCheck.SuccessRehashNeeded,
            _ => PasswordCheck.Failed,
        };

    public PasswordCheck VerifyDummy(string password)
    {
        _hasher.VerifyHashedPassword(new Subject(), _dummyHash.Value, password);
        return PasswordCheck.Failed;
    }
}
