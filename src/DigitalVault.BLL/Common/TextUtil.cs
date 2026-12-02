using System.Globalization;

namespace DigitalVault.BLL.Common;

internal static class TextUtil
{
    /// <summary>Cuts to at most <paramref name="max"/> UTF-16 units without leaving half of a surrogate pair at the end.</summary>
    public static string Truncate(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        var length = max;
        if (length > 0 && char.IsHighSurrogate(value[length - 1]))
        {
            length--;
        }

        return value[..length];
    }

    public static string? TruncateOrNull(string? value, int max)
        => string.IsNullOrEmpty(value) ? null : Truncate(value, max);
}
