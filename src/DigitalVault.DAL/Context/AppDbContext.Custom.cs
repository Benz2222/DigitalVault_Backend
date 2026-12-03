using DigitalVault.DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace DigitalVault.DAL.Context;

/// <summary>
/// Hand-written part of <see cref="AppDbContext"/>. The EF model (<c>AppDbContext.cs</c> and <c>Entities/*.cs</c>) is
/// code-first and is the single source of truth for the schema; the original database-first scaffold was used once and
/// is retired — edit the model files directly. Provider-specific SQL (CHECK constraints, index filters) lives only in
/// <c>SqlDialect.cs</c>. Cross-cutting save rules (timestamps, concurrency stamps, append-only) live in this file.
/// </summary>
public partial class AppDbContext
{
    private readonly TimeProvider _timeProvider;

    /// <summary>Allows a derived (e.g. test) context to supply its own options type.</summary>
    protected AppDbContext(DbContextOptions options, TimeProvider? timeProvider = null)
        : base(options)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder)
    {
        // Extra/override configurations (IEntityTypeConfiguration<T>) live in Configurations/ and run after the main model.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        base.ConfigureConventions(configurationBuilder);
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<NullableUtcDateTimeConverter>();
    }

    // The parameterless overloads delegate to these two, so every save path runs the rules.
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplySaveRules();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplySaveRules();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Marks the concurrency stamp as modified so the entity's stamp changes (and conflicting writers are detected)
    /// even though none of its own columns changed — e.g. when children are changed under a parent aggregate.
    /// </summary>
    internal void TouchConcurrency(IHasConcurrencyStamp entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        Entry(entity).Property(nameof(IHasConcurrencyStamp.ConcurrencyStamp)).IsModified = true;
    }

    /// <summary>
    /// Sets the stamp the client last read as the concurrency <c>OriginalValue</c> (the value the UPDATE compares), without
    /// touching the current value. Repositories must use this and never assign <c>ConcurrencyStamp</c> directly: the save
    /// hook generates the new stamp itself.
    /// </summary>
    internal void SetExpectedConcurrencyStamp(IHasConcurrencyStamp entity, Guid expected)
    {
        ArgumentNullException.ThrowIfNull(entity);
        Entry(entity).Property(nameof(IHasConcurrencyStamp.ConcurrencyStamp)).OriginalValue = expected;
    }

    private void ApplySaveRules()
    {
        if (ChangeTracker.AutoDetectChangesEnabled)
        {
            ChangeTracker.DetectChanges();
        }

        var entries = ChangeTracker.Entries().ToList();

        // Guard first, before anything is changed.
        foreach (var entry in entries)
        {
            if (entry.Entity is IAppendOnly && entry.State is EntityState.Modified or EntityState.Deleted)
            {
                throw new InvalidOperationException($"{entry.Metadata.ClrType.Name} is append-only.");
            }

            if (entry.State == EntityState.Modified
                && entry.Entity is IHasCreatedAt
                && entry.Property(nameof(IHasCreatedAt.CreatedAt)).IsModified)
            {
                throw new InvalidOperationException($"{entry.Metadata.ClrType.Name}.CreatedAt is immutable.");
            }
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        foreach (var entry in entries)
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    ApplyAdded(entry, now);
                    break;
                case EntityState.Modified:
                    ApplyModified(entry, now);
                    break;
            }
        }
    }

    private static void ApplyAdded(EntityEntry entry, DateTime now)
    {
        if (entry.Entity is IHasConcurrencyStamp stamped && stamped.ConcurrencyStamp == Guid.Empty)
        {
            stamped.ConcurrencyStamp = Guid.NewGuid();
        }

        if (entry.Entity is IHasCreatedAt created && created.CreatedAt == default)
        {
            created.CreatedAt = now;
        }

        if (entry.Entity is IHasUpdatedAt updated && updated.UpdatedAt == default)
        {
            updated.UpdatedAt = entry.Entity is IHasCreatedAt c ? c.CreatedAt : now;
        }

        if (entry.Entity is AuditLog audit && audit.Timestamp == default)
        {
            audit.Timestamp = now;
        }

        if (entry.Entity is HandoverStatusHistory history && history.OccurredAt == default)
        {
            history.OccurredAt = now;
        }

        if (entry.Entity is DigitalSignature signature && signature.SignedAt == default)
        {
            signature.SignedAt = now;
        }

        if (entry.Entity is BeneficiaryReceipt receipt && receipt.ConfirmedAt == default)
        {
            receipt.ConfirmedAt = now;
        }

        foreach (var property in entry.Properties)
        {
            var metadata = property.Metadata;
            if (metadata.IsShadowProperty())
            {
                continue;
            }

            var isUnsetDate = metadata.ClrType == typeof(DateTime)
                && property.CurrentValue is DateTime value
                && value == default;

            var isUnsetGuid = metadata.ClrType == typeof(Guid)
                && !metadata.IsKey()
                && metadata.Name != nameof(IHasConcurrencyStamp.ConcurrencyStamp)
                && property.CurrentValue is Guid guid
                && guid == Guid.Empty;

            if (isUnsetDate || isUnsetGuid)
            {
                throw new InvalidOperationException($"{entry.Metadata.ClrType.Name}.{metadata.Name} was not set.");
            }
        }
    }

    private static void ApplyModified(EntityEntry entry, DateTime now)
    {
        if (entry.Entity is IHasUpdatedAt && !entry.Property(nameof(IHasUpdatedAt.UpdatedAt)).IsModified)
        {
            entry.Property(nameof(IHasUpdatedAt.UpdatedAt)).CurrentValue = now;
        }

        if (entry.Entity is IHasConcurrencyStamp)
        {
            // OriginalValue is left untouched: it is what the UPDATE ... WHERE ConcurrencyStamp = @original compares.
            entry.Property(nameof(IHasConcurrencyStamp.ConcurrencyStamp)).CurrentValue = Guid.NewGuid();
        }
    }
}
