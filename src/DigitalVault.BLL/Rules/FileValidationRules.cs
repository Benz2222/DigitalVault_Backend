using System.Security.Cryptography;
using DigitalVault.BLL.Exceptions;

namespace DigitalVault.BLL.Rules;

public sealed record ValidatedFile(
    string SafeFileName,
    string ContentType,
    byte[] Content,
    long SizeBytes,
    string Sha256Hex);

public static class FileValidationRules
{
    public const string FileTooLargeCode = "FILE_TOO_LARGE";
    public const string UnsupportedMediaTypeCode = "UNSUPPORTED_MEDIA_TYPE";

    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegMagic = [0xFF, 0xD8, 0xFF];

    public static string ValidateMetadata(string? fileName, string? contentType, long declaredSizeBytes, long maxFileSizeBytes)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["file"] = ["File name is required."] });
        }

        if (declaredSizeBytes <= 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["file"] = ["File must not be empty."] });
        }

        if (declaredSizeBytes > maxFileSizeBytes)
        {
            throw new PayloadTooLargeException(
                $"File exceeds the maximum allowed size of {maxFileSizeBytes} bytes.",
                FileTooLargeCode);
        }

        var ext = Path.GetExtension(fileName.Trim()).ToLowerInvariant();
        var mime = NormalizeMime(contentType);

        var canonicalMime = (ext, mime) switch
        {
            (".pdf", "application/pdf") => "application/pdf",
            (".png", "image/png") => "image/png",
            (".jpg" or ".jpeg", "image/jpeg") => "image/jpeg",
            _ => null,
        };

        if (canonicalMime is null)
        {
            throw new UnsupportedMediaTypeException(
                "Only PDF, PNG, and JPEG files are supported.",
                UnsupportedMediaTypeCode);
        }

        return canonicalMime;
    }

    public static bool MatchesMagicBytes(ReadOnlySpan<byte> content, string canonicalMimeType) => canonicalMimeType switch
    {
        "application/pdf" => content.Length >= PdfMagic.Length && content[..PdfMagic.Length].SequenceEqual(PdfMagic),
        "image/png" => content.Length >= PngMagic.Length && content[..PngMagic.Length].SequenceEqual(PngMagic),
        "image/jpeg" => content.Length >= JpegMagic.Length && content[..JpegMagic.Length].SequenceEqual(JpegMagic),
        _ => false,
    };

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data)
        => Convert.ToHexStringLower(SHA256.HashData(data));

    public static async Task<ValidatedFile> ValidateAndReadAsync(
        Stream content,
        string? fileName,
        string? contentType,
        long declaredSizeBytes,
        long maxFileSizeBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var canonicalMime = ValidateMetadata(fileName, contentType, declaredSizeBytes, maxFileSizeBytes);

        // Read bounded by maxFileSizeBytes + 1 so spoofed Content-Length cannot bypass the size limit.
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = await content.ReadAsync(chunk, ct)) > 0)
        {
            totalRead += read;
            if (totalRead > maxFileSizeBytes)
            {
                throw new PayloadTooLargeException(
                    $"File exceeds the maximum allowed size of {maxFileSizeBytes} bytes.",
                    FileTooLargeCode);
            }

            buffer.Write(chunk, 0, read);
        }

        if (totalRead == 0)
        {
            throw new ValidationException("One or more validation errors occurred.",
                new Dictionary<string, string[]> { ["file"] = ["File must not be empty."] });
        }

        var bytes = buffer.ToArray();
        if (!MatchesMagicBytes(bytes, canonicalMime))
        {
            throw new UnsupportedMediaTypeException(
                "File signature does not match the declared file type.",
                UnsupportedMediaTypeCode);
        }

        var safeName = Path.GetFileName(fileName!.Trim());
        var sha256 = ComputeSha256Hex(bytes);

        return new ValidatedFile(safeName, canonicalMime, bytes, bytes.LongLength, sha256);
    }

    private static string NormalizeMime(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType))
        {
            return string.Empty;
        }

        var semi = contentType.IndexOf(';');
        var raw = semi >= 0 ? contentType[..semi] : contentType;
        return raw.Trim().ToLowerInvariant();
    }
}
