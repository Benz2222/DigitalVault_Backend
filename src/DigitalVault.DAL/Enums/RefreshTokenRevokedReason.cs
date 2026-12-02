namespace DigitalVault.DAL.Enums;

public enum RefreshTokenRevokedReason
{
    Rotated,
    Logout,
    ReuseDetected,
    PasswordChanged,
    AdminRevoked,
    PasswordReset,
    SessionRevoked,
    TwoFactorChanged,
}
