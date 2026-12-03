using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Services.Vaults;

namespace DigitalVault.BLL.Rules;

public sealed record ValidatedFile(
    string SafeFileName,
    string ContentType,
    byte[] Content,
    long SizeBytes,
    string Sha256Hex);

/// <summary>Validation rules for handover evidence and death certificates (PDF, PNG, JPEG only).</summary>
public static class FileValidationRules
{
    public const int DefaultMaxFileBytes = DocumentRules.MaxFileBytes;
    public const string FileTooLargeCode = "FILE_TOO_LARGE";
    public const string UnsupportedMediaTypeCode = "UNSUPPORTED_MEDIA_TYPE";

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

    public static bool MatchesMagicBytes(ReadOnlySpan<byte> content, string canonicalMimeType)
    {
        var probeName = canonicalMimeType switch
        {
            "application/pdf" => "file.pdf",
            "image/png" => "file.png",
            "image/jpeg" => "file.jpg",
            _ => null,
        };

        if (probeName is null)
        {
            return false;
        }

        try
        {
            return DocumentRules.DetectContentType(probeName, content) == canonicalMimeType;
        }
        catch (UnsupportedMediaTypeException)
        {
            return false;
        }
    }

    public static string ComputeSha256Hex(ReadOnlySpan<byte> data) => DocumentRules.Sha256Hex(data);

    public static async Task<ValidatedFile> ValidateAndReadAsync(
        Stream content,
        string? fileName,
        string? contentType,
        long declaredSizeBytes,
        long maxFileSizeBytes = DefaultMaxFileBytes,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var declaredMime = ValidateMetadata(fileName, contentType, declaredSizeBytes, maxFileSizeBytes);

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
        var safeName = DocumentRules.SanitizeFileName(fileName);
        string detectedMime;
        try
        {
            detectedMime = DocumentRules.DetectContentType(safeName, bytes);
        }
        catch (UnsupportedMediaTypeException ex)
        {
            throw new UnsupportedMediaTypeException(ex.Message, UnsupportedMediaTypeCode, ex);
        }

        if (detectedMime == "text/plain" || detectedMime != declaredMime)
        {
            throw new UnsupportedMediaTypeException(
                "Only PDF, PNG, and JPEG files are supported, and the file content must match its extension.",
                UnsupportedMediaTypeCode);
        }

        return new ValidatedFile(safeName, detectedMime, bytes, bytes.LongLength, DocumentRules.Sha256Hex(bytes));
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
