using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace DigitalVault.Tests.Integration;

/// <summary>Upgrading a database that already has data (previous schema) to the one with INVITATIONS keeps the data and enforces the new rules.</summary>
public sealed class InvitationMigrationTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261209060813_AdminBilling";
    private readonly string _database = $"dv_migprev_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    private AppDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);

    public async Task InitializeAsync() => _connectionString = await TestInfrastructure.PostgresContainer.ConnectionStringForAsync(_database);

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var ctx = CreateContext();
        await ctx.Database.EnsureDeletedAsync();
    }

    [Fact]
    public async Task UpgradeFromPreviousSchemaWithData_KeepsRows_CreatesInvitations_AndEnforcesOnePendingPerVault()
    {
        int vaultId, ownerId;
        await using (var old = CreateContext())
        {
            await old.GetService<IMigrator>().MigrateAsync(PreviousMigration);
            Assert.DoesNotContain("AddInvitations", string.Join(',', await old.Database.GetAppliedMigrationsAsync()));

            var role = await old.Roles.SingleAsync(r => r.RoleName == "Owner");
            var owner = new User { FullName = "Old Owner", Email = "old.owner@mig.test", Status = UserStatus.Active, SecurityStamp = Guid.NewGuid() };
            owner.Roles.Add(role);
            old.Users.Add(owner);
            await old.SaveChangesAsync();
            var vault = new Vault { OwnerId = owner.UserId, VaultName = "Old Vault", Status = VaultStatus.Active };
            old.DigitalVaults.Add(vault);
            await old.SaveChangesAsync();
            ownerId = owner.UserId;
            vaultId = vault.VaultId;
        }

        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
        Assert.False(ctx.Database.HasPendingModelChanges());
        Assert.Equal("Old Vault", (await ctx.DigitalVaults.SingleAsync(v => v.VaultId == vaultId)).VaultName);
        Assert.Equal(0, await ctx.Invitations.CountAsync());
        Assert.False(await ctx.ProofOfLives.AnyAsync(p => p.UserId == ownerId)); // no schedule is invented by the migration (the monitor job backfills)

        Invitation New(string hash, InvitationStatus status) => new()
        {
            VaultId = vaultId,
            Email = "x@mig.test",
            InvitationType = InvitationType.Executor,
            TokenHash = hash,
            Status = status,
            InvitedByUserId = ownerId,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(7),
        };

        ctx.Invitations.Add(New(new string('a', 64), InvitationStatus.Pending));
        await ctx.SaveChangesAsync();

        ctx.Invitations.Add(New(new string('b', 64), InvitationStatus.Pending));
        await Assert.ThrowsAnyAsync<Exception>(() => ctx.SaveChangesAsync()); // second Pending on the same vault
        ctx.ChangeTracker.Clear();

        ctx.Invitations.Add(New(new string('a', 64), InvitationStatus.Revoked));
        await Assert.ThrowsAnyAsync<Exception>(() => ctx.SaveChangesAsync()); // token hash is unique
    }
}
