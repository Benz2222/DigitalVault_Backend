using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Security;
using DigitalVault.DAL.Context;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DigitalVault.Tests.Integration.Handover;

/// <summary>
/// Isolated PostgreSQL database (migrated via MigrateAsync from all EF Core migrations) and real API host
/// for Handover workflow integration tests.
/// </summary>
public abstract class HandoverIntegrationTestBase : IAsyncLifetime
{
    protected const string DefaultPassword = "Correct-Horse-Battery-9";

    private readonly string _database = $"dv_handover_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    protected FixedTimeProvider Time { get; } = new(new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc));

    protected FakeEmailSender Mail { get; } = new();

    protected AuthApiFactory Factory { get; private set; } = null!;

    protected HttpClient Client { get; private set; } = null!;

    protected virtual IDictionary<string, string?>? ExtraConfigOverrides => null;

    public async Task InitializeAsync()
    {
        _connectionString = await PostgresContainer.ConnectionStringForAsync(_database);

        await using (var ctx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options,
            Time))
        {
            await ctx.Database.MigrateAsync();
        }

        var overrides = new Dictionary<string, string?>
        {
            ["Database:MigrateOnStartup"] = "false",
            ["Database:SeedDevData"] = "false",
        };

        if (ExtraConfigOverrides is not null)
        {
            foreach (var pair in ExtraConfigOverrides)
            {
                if (pair.Value is null)
                {
                    overrides.Remove(pair.Key);
                }
                else
                {
                    overrides[pair.Key] = pair.Value;
                }
            }
        }

        Factory = new AuthApiFactory(_connectionString, Time, Mail, overrides: overrides);
        Client = Factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        Client.Dispose();
        await Factory.DisposeAsync();
        NpgsqlConnection.ClearAllPools();

        await using var ctx = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);
        await ctx.Database.EnsureDeletedAsync();
    }

    protected static string NewEmail(string prefix) => $"{prefix}.{Guid.NewGuid():N}@handover.test";

    protected async Task<T> WithDbAsync<T>(Func<AppDbContext, Task<T>> action)
    {
        using var scope = Factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    protected Task WithDbAsync(Func<AppDbContext, Task> action)
        => WithDbAsync(async db =>
        {
            await action(db);
            return 0;
        });

    /// <summary>Seeds a user; an Executor gets an Admin-verified Executor professional profile.</summary>
    protected Task<(User User, string Token)> SeedAndLoginAsync(string fullName, string emailPrefix, params string[] roles)
        => SeedUserAsync(fullName, emailPrefix, verifiedProfessional: true, roles);

    /// <summary>A user with the Executor role but no professional profile (the shape of an executor who accepted an invitation).</summary>
    protected Task<(User User, string Token)> SeedInvitedStyleExecutorAsync(string fullName, string emailPrefix)
        => SeedUserAsync(fullName, emailPrefix, verifiedProfessional: false, RoleNames.Executor);

    private async Task<(User User, string Token)> SeedUserAsync(
        string fullName,
        string emailPrefix,
        bool verifiedProfessional,
        params string[] roles)
    {
        var email = NewEmail(emailPrefix).ToLowerInvariant();
        var passwordService = Factory.Services.GetRequiredService<IPasswordService>();
        var encryption = Factory.Services.GetRequiredService<IEncryptionService>();
        var passwordHash = passwordService.Hash(DefaultPassword);

        var user = await WithDbAsync(async db =>
        {
            var roleEntities = await db.Roles
                .Where(r => roles.Contains(r.RoleName))
                .ToListAsync();

            var entity = new User
            {
                FullName = fullName,
                Email = email,
                Status = UserStatus.Active,
                SecurityStamp = Guid.NewGuid(),
                Authentication = new Authentication
                {
                    PasswordHash = passwordHash,
                    FailedLoginCount = 0,
                },
            };

            foreach (var role in roleEntities)
            {
                entity.Roles.Add(role);
            }

            db.Users.Add(entity);
            await db.SaveChangesAsync();

            if (verifiedProfessional && roles.Contains(RoleNames.Executor, StringComparer.Ordinal))
            {
                db.ProfessionalProfiles.Add(new ProfessionalProfile
                {
                    UserId = entity.UserId,
                    ProfessionType = ProfessionalType.Executor,
                    MaxActiveCases = 10,
                    IsAcceptingCases = true,
                    VerifiedAt = Time.GetUtcNow().UtcDateTime,
                });
                await db.SaveChangesAsync();
            }

            if (roles.Contains(RoleNames.LegalVerifier, StringComparer.Ordinal))
            {
                using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var spki = ecdsa.ExportSubjectPublicKeyInfo();
                var pkcs8 = ecdsa.ExportPkcs8PrivateKey();
                try
                {
                    db.SigningKeys.Add(new SigningKey
                    {
                        UserId = entity.UserId,
                        KeyVersion = 1,
                        Algorithm = SigningAlgorithm.EcdsaP256Sha256,
                        PublicKeyPem = ecdsa.ExportSubjectPublicKeyInfoPem(),
                        PublicKeyFingerprint = Convert.ToHexStringLower(SHA256.HashData(spki)),
                        PrivateKeyEncrypted = encryption.Encrypt(pkcs8, entity.UserId, SigningKeyService.KeyEncryptionPurpose),
                        Status = SigningKeyStatus.Active,
                    });
                    await db.SaveChangesAsync();
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(pkcs8);
                }
            }

            return entity;
        });

        var token = await LoginTokenAsync(email);
        return (user, token);
    }

    protected async Task<string> LoginTokenAsync(string email, string password = DefaultPassword)
    {
        var response = await PostJsonAsync("/api/v1/auth/login", new { email, password });
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        return body.GetProperty("accessToken").GetString()!;
    }

    protected async Task<Vault> SeedVaultAsync(
        int ownerId,
        string vaultName,
        IReadOnlyList<(int BeneficiaryId, decimal Allocation)> allocations,
        VaultStatus status = VaultStatus.Active,
        string? vaultInstructions = "Deliver sealed instructions to beneficiaries.",
        string? assetInstructions = "Follow asset handover steps.")
    {
        var encryption = Factory.Services.GetRequiredService<IEncryptionService>();
        var protector = Factory.Services.GetRequiredService<AssetSecretProtector>();

        return await WithDbAsync(async db =>
        {
            var vault = new Vault
            {
                OwnerId = ownerId,
                VaultName = vaultName,
                Description = "Integration test vault",
                Status = status,
            };
            db.DigitalVaults.Add(vault);
            await db.SaveChangesAsync();

            if (vaultInstructions is not null)
            {
                var vaultPlain = Encoding.UTF8.GetBytes(vaultInstructions);
                vault.HandoverInstructionsEncrypted = encryption.Encrypt(vaultPlain, ownerId, $"vault-instructions:{vault.VaultId}");
                CryptographicOperations.ZeroMemory(vaultPlain);
            }

            var asset = new DigitalAsset
            {
                VaultId = vault.VaultId,
                AssetName = "Primary Crypto Wallet",
                AssetType = "CryptoWallet",
                Description = "Hardware wallet backup",
                Status = AssetStatus.Active,
            };
            db.DigitalAssets.Add(asset);
            await db.SaveChangesAsync();

            var dek = protector.NewDataKey();
            try
            {
                asset.EncryptedPayload = protector.Encrypt(dek, asset.AssetId, 1, "{\"seed\":\"top-secret\"}"u8);
                if (assetInstructions is not null)
                {
                    var assetPlain = Encoding.UTF8.GetBytes(assetInstructions);
                    asset.HandoverInstructionsEncrypted = protector.EncryptInstructions(dek, asset.AssetId, 1, assetPlain);
                    CryptographicOperations.ZeroMemory(assetPlain);
                }

                db.EncryptionKeys.Add(new EncryptionKey
                {
                    AssetId = asset.AssetId,
                    EncryptedKey = protector.WrapDataKey(dek, ownerId, asset.AssetId),
                    Algorithm = AssetSecretProtector.Algorithm,
                    KeyVersion = 1,
                    Status = "Active",
                });

                foreach (var (beneficiaryId, allocation) in allocations)
                {
                    db.BeneficiaryAssignments.Add(new BeneficiaryAssignment
                    {
                        AssetId = asset.AssetId,
                        BeneficiaryId = beneficiaryId,
                        Allocation = allocation,
                        Status = BeneficiaryAssignmentStatus.Active,
                    });
                }

                await db.SaveChangesAsync();
                return vault;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(dek);
            }
        });
    }

    protected async Task<HttpResponseMessage> GetAsync(string path, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> PostJsonAsync(string path, object? body = null, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> PutJsonAsync(string path, object body, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, path) { Content = JsonContent.Create(body) };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> DeleteAsync(string path, string? bearer = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected async Task<HttpResponseMessage> PostMultipartFileAsync(
        string path,
        byte[] content,
        string fileName,
        string contentType,
        string? bearer = null,
        IDictionary<string, string>? fields = null)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(content);
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        form.Add(fileContent, "file", fileName);

        if (fields is not null)
        {
            foreach (var (key, value) in fields)
            {
                form.Add(new StringContent(value), key);
            }
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return await Client.SendAsync(request);
    }

    protected static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    protected static async Task AssertProblemAsync(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await JsonAsync(response);
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.Equal(status, body.GetProperty("status").GetInt32());
    }

    protected static byte[] CreateSamplePdfBytes(string tag = "sample")
        => Encoding.ASCII.GetBytes($"%PDF-1.7\n% {tag}\n1 0 obj\n<<>>\nendobj\n");

    protected static byte[] CreateSamplePngBytes()
        => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
}
