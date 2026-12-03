using System.Buffers.Binary;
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
/// Isolated PostgreSQL database (created via EnsureCreatedAsync from the current EF model) and real API host
/// for Handover workflow integration tests.
/// </summary>
public abstract class HandoverIntegrationTestBase : IAsyncLifetime
{
    protected const string DefaultPassword = "Correct-Horse-Battery-9";

    private readonly string _database = $"dv_handover_{Guid.NewGuid():N}";
    private readonly string _storageRoot = Path.Combine(Path.GetTempPath(), $"dv-handover-int-{Guid.NewGuid():N}");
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
            await ctx.Database.EnsureCreatedAsync();
        }

        var overrides = new Dictionary<string, string?>
        {
            ["Database:MigrateOnStartup"] = "false",
            ["Database:SeedDevData"] = "false",
            ["Storage:RootPath"] = _storageRoot,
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

        if (Directory.Exists(_storageRoot))
        {
            Directory.Delete(_storageRoot, recursive: true);
        }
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

    protected async Task<(User User, string Token)> SeedAndLoginAsync(
        string fullName,
        string emailPrefix,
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

    protected async Task<Vault> SeedDraftVaultAsync(
        int ownerId,
        string vaultName,
        IReadOnlyList<(int BeneficiaryId, decimal Allocation)> allocations,
        VaultStatus status = VaultStatus.Draft,
        string? vaultInstructions = "Deliver sealed instructions to beneficiaries.",
        string? assetInstructions = "Follow asset handover steps.")
    {
        var encryption = Factory.Services.GetRequiredService<IEncryptionService>();

        return await WithDbAsync(async db =>
        {
            var vault = new Vault
            {
                OwnerId = ownerId,
                VaultName = vaultName,
                Description = "Integration test vault",
                Status = status,
                HandoverInstructionsEncrypted = vaultInstructions is null
                    ? null
                    : encryption.Encrypt(Encoding.UTF8.GetBytes(vaultInstructions), ownerId, "vault-handover-instructions"),
            };
            db.DigitalVaults.Add(vault);
            await db.SaveChangesAsync();

            var dek = RandomNumberGenerator.GetBytes(32);
            try
            {
                var asset = new DigitalAsset
                {
                    VaultId = vault.VaultId,
                    AssetName = "Primary Crypto Wallet",
                    AssetType = "CryptoWallet",
                    Description = "Hardware wallet backup",
                    Status = AssetStatus.Active,
                    EncryptedPayload = EncryptWithDek("{\"seed\":\"top-secret\"}"u8, dek, 1),
                    HandoverInstructionsEncrypted = assetInstructions is null
                        ? null
                        : EncryptWithDek(Encoding.UTF8.GetBytes(assetInstructions), dek, 1),
                };
                db.DigitalAssets.Add(asset);
                await db.SaveChangesAsync();

                db.EncryptionKeys.Add(new EncryptionKey
                {
                    AssetId = asset.AssetId,
                    EncryptedKey = encryption.Encrypt(dek, ownerId, $"asset-dek:{asset.AssetId}:v1"),
                    Algorithm = "AES-256-GCM",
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

    private static byte[] EncryptWithDek(ReadOnlySpan<byte> plaintext, byte[] dek, int keyVersion)
    {
        const byte formatVersion = 1;
        const int headerSize = 5;
        const int nonceSize = 12;
        const int tagSize = 16;

        var envelope = new byte[headerSize + nonceSize + tagSize + plaintext.Length];
        envelope[0] = formatVersion;
        BinaryPrimitives.WriteInt32BigEndian(envelope.AsSpan(1, 4), keyVersion);

        var nonce = envelope.AsSpan(headerSize, nonceSize);
        var tag = envelope.AsSpan(headerSize + nonceSize, tagSize);
        var ciphertext = envelope.AsSpan(headerSize + nonceSize + tagSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(dek, tagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, envelope.AsSpan(0, headerSize));
        return envelope;
    }
}
