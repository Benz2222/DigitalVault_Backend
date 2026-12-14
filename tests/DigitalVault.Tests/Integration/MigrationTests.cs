using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DigitalVault.Tests.Integration;

/// <summary>The committed migrations apply to an empty PostgreSQL database and match the EF model.</summary>
public sealed class MigrationTests : IAsyncLifetime
{
    private readonly string _database = $"dv_mig_{Guid.NewGuid():N}";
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
    public async Task Given_EmptyDatabase_When_MigrateAsync_Then_AppliesInitialCreateWithSeedAndNoPendingModelChanges()
    {
        await using var ctx = CreateContext();

        await ctx.Database.MigrateAsync();

        Assert.Empty(await ctx.Database.GetPendingMigrationsAsync());
        var applied = (await ctx.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(9, applied.Count);
        Assert.Contains("InitialCreate", applied[0]);
        Assert.Contains("AddAuthOtpAndSecurityStamp", applied[1]);
        Assert.Contains("AddTwoFactorSessionsAndExternalLogins", applied[2]);
        Assert.Contains("AddStoredFiles", applied[3]);
        Assert.Contains("AddExecutorLegalHandoverSchema", applied[4]);
        Assert.Contains("AddAdminAndDocSignatureSchema", applied[5]);
        Assert.Contains("AddVnPaySubscriptions", applied[6]);
        Assert.Contains("AdminBilling", applied[7]);
        Assert.Contains("AddInvitations", applied[8]);
        Assert.False(ctx.Database.HasPendingModelChanges(), "The model differs from the last migration snapshot: add a migration.");

        var roles = await ctx.Roles.AsNoTracking().OrderBy(r => r.RoleId).Select(r => r.RoleName).ToListAsync();
        Assert.Equal(["Admin", "Owner", "Executor", "Beneficiary", "LegalVerifier"], roles);

        var plans = await ctx.SubscriptionPlans.AsNoTracking().OrderBy(p => p.PlanId).Select(p => new { p.PlanName, p.MaxVaults, p.MaxStorageBytes, p.Price }).ToListAsync();
        Assert.Equal(["Free", "Premium"], plans.Select(p => p.PlanName));
        Assert.Equal([1, 10], plans.Select(p => p.MaxVaults));
        Assert.Equal([52_428_800L, 2_147_483_648L], plans.Select(p => p.MaxStorageBytes));
        Assert.Equal([0m, 99000m], plans.Select(p => p.Price));
    }

    [Fact]
    public async Task Given_MigratedDatabase_When_InsertRoleWithoutId_Then_IdentityStartsAfterSeed()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();

        var role = new Role { RoleName = "Extra" };
        ctx.Roles.Add(role);
        await ctx.SaveChangesAsync();

        Assert.Equal(6, role.RoleId);
    }

[Fact]    public async Task Given_MigratedDatabase_When_InsertPlanWithoutId_Then_IdentityStartsAfterSeed()    {        await using var ctx = CreateContext();        await ctx.Database.MigrateAsync();        var plan = new SubscriptionPlan { PlanName = "Extra", MaxVaults = 1, MaxStorageBytes = 1, Price = 1m, DurationDays = 1, IsActive = true };        ctx.SubscriptionPlans.Add(plan);        await ctx.SaveChangesAsync();        Assert.Equal(3, plan.PlanId);    }
    [Fact]
    public async Task Given_MigratedDatabase_When_MigrateAgain_Then_NoOp()
    {
        await using var ctx = CreateContext();
        await ctx.Database.MigrateAsync();
        await ctx.Database.MigrateAsync();

        Assert.Equal(5, await ctx.Roles.CountAsync());
    }
}
