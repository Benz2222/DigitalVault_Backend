using System.Net;
using System.Reflection;
using System.Text.Json.Nodes;
using DigitalVault.API.Swagger;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.AspNetCore.Mvc;

namespace DigitalVault.Tests.Integration;

/// <summary>The generated OpenAPI document is the contract the frontend reads: enums, error codes, limits, success statuses.</summary>
public sealed class SwaggerDocumentTests
{
    private const string DummyConn =
        "Host=localhost;Port=1;Database=dv_never_connected;Username=unused;Password=unused;Timeout=1";

    [Fact]
    public async Task Given_SwaggerEnabled_When_ReadDocument_Then_ItDocumentsEnumsErrorsLimitsAndSuccessStatuses()
    {
        await using var factory = new AuthApiFactory(DummyConn, new FixedTimeProvider(DateTime.UtcNow), new FakeEmailSender(),
            new Dictionary<string, string?> { ["Database:MigrateOnStartup"] = "false" }, "Development", true);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var schemas = doc["components"]!["schemas"]!;
        JsonNode Op(string path, string method) => doc["paths"]![path]![method]!;

        // Enums: roles (array items), 2FA method (nullable keeps null), Owner status/type fields.
        Assert.Equal(["Admin", "Owner", "Executor", "Beneficiary", "LegalVerifier"],
            Strings(schemas["UserDto"]!["properties"]!["roles"]!["items"]!["enum"]!));
        Assert.Equal(["Email", "Totp"], Strings(schemas["TwoFactorChallengeResponse"]!["properties"]!["method"]!["enum"]!));
        var statusMethod = schemas["TwoFactorStatusDto"]!["properties"]!["method"]!["enum"]!.AsArray();
        Assert.Contains(statusMethod, n => n is null);
        Assert.Contains(statusMethod, n => n?.GetValue<string>() == "Totp");
        Assert.Contains("UnderHandover", Strings(schemas["VaultDto"]!["properties"]!["status"]!["enum"]!));
        Assert.Contains("Cryptocurrency", Strings(schemas["CreateAssetRequest"]!["properties"]!["category"]!["enum"]!));
        Assert.Contains("OwnershipProof", Strings(schemas["DocumentDto"]!["properties"]!["documentType"]!["enum"]!));
        Assert.Contains("Pending_Legal", Strings(schemas["OwnerHandoverCaseDto"]!["properties"]!["status"]!["enum"]!));
        var statusParam = Op("/api/v1/vaults", "get")["parameters"]!.AsArray().Single(p => p!["name"]!.GetValue<string>() == "Status");
        Assert.Contains("Closed", Strings(statusParam!["schema"]!["enum"]!));

        // Errors: login lists its 401 codes and the shared problem+json schema; rate limit; success 200 + 202; no Bearer.
        var login = Op("/api/v1/auth/login", "post");
        var unauthorized = login["responses"]!["401"]!;
        foreach (var code in new[] { "INVALID_CREDENTIALS", "ACCOUNT_LOCKED_OUT", "EMAIL_NOT_VERIFIED", "ACCOUNT_DISABLED" })
        {
            Assert.Contains(code, unauthorized["description"]!.GetValue<string>());
        }

        Assert.EndsWith("/ProblemResponse", unauthorized["content"]!["application/problem+json"]!["schema"]!["$ref"]!.GetValue<string>());
        Assert.NotNull(login["responses"]!["429"]);
        Assert.NotNull(login["responses"]!["200"]!["content"]);
        Assert.NotNull(login["responses"]!["202"]);
        Assert.Null(login["security"]);
        var problem = schemas["ProblemResponse"]!["properties"]!.AsObject().Select(p => p.Key).ToList();
        foreach (var field in new[] { "type", "title", "status", "detail", "traceId", "code", "errors" })
        {
            Assert.Contains(field, problem);
        }

        // Success statuses keep their schema; Bearer only where a user is required; role policy adds 403; resource ids add 404.
        var register = Op("/api/v1/auth/register", "post");
        Assert.NotNull(register["responses"]!["201"]!["content"]);
        Assert.Null(register["responses"]!["200"]);
        Assert.NotNull(Op("/api/v1/me/password", "put")["security"]);
        Assert.NotNull(Op("/api/v1/auth/logout", "post")["responses"]!["204"]);
        var deleteVault = Op("/api/v1/vaults/{vaultId}", "delete");
        Assert.NotNull(deleteVault["responses"]!["204"]);
        Assert.NotNull(deleteVault["responses"]!["403"]);
        Assert.NotNull(deleteVault["responses"]!["404"]);
        Assert.Contains("VAULT_NOT_EDITABLE", deleteVault["responses"]!["409"]!["description"]!.GetValue<string>());
        Assert.NotNull(Op("/api/v1/vaults/{vaultId}/assets/{assetId}/documents", "post")["responses"]!["201"]!["content"]);

        // Limits: new passwords have min/max, login only max; 2FA code accepts a recovery code.
        var registerPassword = schemas["RegisterRequest"]!["properties"]!["password"]!;
        Assert.Equal(12, registerPassword["minLength"]!.GetValue<int>());
        Assert.Equal(128, registerPassword["maxLength"]!.GetValue<int>());
        Assert.Contains("letter", registerPassword["description"]!.GetValue<string>());
        Assert.Equal(12, schemas["ResetPasswordRequest"]!["properties"]!["newPassword"]!["minLength"]!.GetValue<int>());
        var loginPassword = schemas["LoginRequest"]!["properties"]!["password"]!;
        Assert.Null(loginPassword["minLength"]);
        Assert.Equal(128, loginPassword["maxLength"]!.GetValue<int>());
        var twoFactorCode = schemas["TwoFactorVerifyRequest"]!["properties"]!["code"]!;
        Assert.Equal(32, twoFactorCode["maxLength"]!.GetValue<int>());
        Assert.Contains("recovery", twoFactorCode["description"]!.GetValue<string>());
    }

    [Fact]
    public void Given_ErrorCatalog_When_CheckKeys_Then_EveryKeyIsARealControllerAction()
    {
        var actions = typeof(DigitalVault.API.Swagger.ErrorCatalog).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Select(m => $"{t.Name.Replace("Controller", string.Empty)}.{m.Name}"))
            .ToHashSet();

        Assert.All(ErrorCatalog.Endpoints.Keys, key => Assert.Contains(key, actions));
    }

    private static List<string> Strings(JsonNode array) => array.AsArray().Select(n => n!.GetValue<string>()).ToList();
}
