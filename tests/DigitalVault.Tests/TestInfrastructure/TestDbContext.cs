using DigitalVault.DAL.Context;
using Microsoft.EntityFrameworkCore;

namespace DigitalVault.Tests.TestInfrastructure;

public class TestItem
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>PostgreSQL system column xmin used as optimistic concurrency token.</summary>
    public uint Version { get; set; }
}

/// <summary>Test-only context deriving from AppDbContext; adds a table with unique index and xmin concurrency token.</summary>
public sealed class TestDbContext : AppDbContext
{
    public TestDbContext(DbContextOptions<TestDbContext> options, TimeProvider? timeProvider = null)
        : base(options, timeProvider)
    {
    }

    public DbSet<TestItem> Items => Set<TestItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<TestItem>(b =>
        {
            b.ToTable("TestItems");
            b.HasKey(x => x.Id);
            b.Property(x => x.Name).HasMaxLength(100).IsRequired();
            b.HasIndex(x => x.Name).IsUnique();
            b.Property(x => x.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        });
    }
}
