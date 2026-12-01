using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace DigitalVault.DAL.Context;

/// <summary>
/// Normalises <see cref="DateTime"/> to UTC. Writing: Local is rejected, Unspecified is treated as UTC.
/// Reading: values come back with <see cref="DateTimeKind.Utc"/>.
/// </summary>
public sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
{
    public UtcDateTimeConverter()
        : base(v => ToUtc(v), v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
    {
    }

    internal static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Unspecified => DateTime.SpecifyKind(value, DateTimeKind.Utc),
        _ => throw new InvalidOperationException("Local DateTime values are not allowed; use UTC."),
    };
}

/// <summary>Nullable counterpart of <see cref="UtcDateTimeConverter"/>.</summary>
public sealed class NullableUtcDateTimeConverter : ValueConverter<DateTime?, DateTime?>
{
    public NullableUtcDateTimeConverter()
        : base(v => ToUtc(v), v => ToKindUtc(v))
    {
    }

    private static DateTime? ToUtc(DateTime? value) => value.HasValue ? UtcDateTimeConverter.ToUtc(value.Value) : null;

    private static DateTime? ToKindUtc(DateTime? value) => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null;
}
