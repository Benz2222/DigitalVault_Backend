using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Exceptions;
using DigitalVault.DAL.Enums;

namespace DigitalVault.BLL.Services.Vaults;

public static class HandoverInstructionRules
{
    public const int MaxLength = 4000;

    /// <summary>Null, empty or whitespace-only text clears the instructions.</summary>
    public static bool IsEmpty(string? instructions) => string.IsNullOrWhiteSpace(instructions);

    public static string? InstructionsError(string? instructions)
        => instructions is not null && instructions.Length > MaxLength
            ? $"Instructions must be at most {MaxLength} characters." : null;
}

/// <summary>Limits and file checks for asset documents. The content type is always decided here, never by the client.</summary>
public static class DocumentRules
{
    public const int MaxFileBytes = 10 * 1024 * 1024;
    public const long MaxTotalBytesPerOwner = 100L * 1024 * 1024;
    public const int MaxActivePerAsset = 20;
    public const int FileNameMaxLength = 255;
    private const string AllowedTypes = "PDF, PNG, JPEG, TXT";

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static string? DocumentTypeError(string? value)
        => ParseType(value) is null ? $"Document type must be one of: {string.Join(", ", Enum.GetNames<AssetDocumentType>())}." : null;

    /// <summary>Exact (case-insensitive) member name only: numbers such as "1" are rejected.</summary>
    public static AssetDocumentType? ParseType(string? value)
    {
        var name = Enum.GetNames<AssetDocumentType>()
            .FirstOrDefault(n => string.Equals(n, value?.Trim(), StringComparison.OrdinalIgnoreCase));
        return name is null ? null : Enum.Parse<AssetDocumentType>(name);
    }

    /// <summary>
    /// Keeps only the last path segment, drops control/format characters (including bidi overrides) and characters that
    /// are unsafe in file names, and limits the length to the column size while keeping the extension.
    /// </summary>
    public static string SanitizeFileName(string? fileName)
    {
        var name = fileName ?? string.Empty;
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0)
        {
            name = name[(slash + 1)..];
        }

        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(c);
            if (char.IsControl(c) || category is UnicodeCategory.Format or UnicodeCategory.LineSeparator
                or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned or UnicodeCategory.PrivateUse)
            {
                continue;
            }

            sb.Append(c is '"' or '<' or '>' or ':' or '*' or '?' or '|' ? '_' : c);
        }

        var clean = sb.ToString().Trim();
        var extension = Path.GetExtension(clean);
        var stem = clean[..^extension.Length].Trim().Trim('.').Trim();
        if (stem.Length == 0)
        {
            stem = "document";
        }

        extension = TextUtil.Truncate(extension, 20);
        return TextUtil.Truncate(stem, FileNameMaxLength - extension.Length) + extension;
    }

    /// <summary>Checks extension AND magic bytes and returns the server-decided content type.</summary>
    /// <exception cref="UnsupportedMediaTypeException">Unknown extension, or the content does not match it.</exception>
    public static string DetectContentType(string sanitizedFileName, ReadOnlySpan<byte> content)
    {
        var extension = Path.GetExtension(sanitizedFileName).ToLowerInvariant();
        var contentType = extension switch
        {
            ".pdf" when content.StartsWith("%PDF-"u8) => "application/pdf",
            ".png" when content.StartsWith(PngSignature) => "image/png",
            ".jpg" or ".jpeg" when content.StartsWith(JpegSignature) => "image/jpeg",
            ".txt" when IsPlainText(content) => "text/plain",
            _ => null,
        };

        return contentType ?? throw new UnsupportedMediaTypeException(
            $"The file type is not allowed. Allowed types: {AllowedTypes}, and the content must match the file extension.");
    }

    private static bool IsPlainText(ReadOnlySpan<byte> content)
    {
        if (content.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        try
        {
            _ = StrictUtf8.GetCharCount(content);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    public static string Sha256Hex(ReadOnlySpan<byte> content) => Convert.ToHexStringLower(SHA256.HashData(content));
}
