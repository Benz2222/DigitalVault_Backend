using System.Net;
using System.Security.Claims;
using DigitalVault.API.Authentication;
using DigitalVault.API.Hubs;
using DigitalVault.BLL.Access;
using DigitalVault.BLL.Common;
using DigitalVault.BLL.Configuration;
using DigitalVault.BLL.DTOs.Common;
using DigitalVault.BLL.DTOs.Conversation;
using DigitalVault.BLL.DTOs.Handover;
using DigitalVault.BLL.DTOs.Legal;
using DigitalVault.BLL.Exceptions;
using DigitalVault.BLL.Integrations;
using DigitalVault.BLL.Interfaces;
using DigitalVault.BLL.Rules;
using DigitalVault.BLL.Security;
using DigitalVault.BLL.Services.Auth;
using DigitalVault.BLL.Services.Common;
using DigitalVault.BLL.Services.Executor;
using DigitalVault.BLL.Services.Handover;
using DigitalVault.BLL.Services.Legal;
using DigitalVault.DAL.Entities;
using DigitalVault.DAL.Enums;
using DigitalVault.Tests.TestInfrastructure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DigitalVault.Tests.Unit.Handover;

public sealed class HandoverRealtimeTests
{
    [Fact]
    public async Task Hub_JoinCase_And_LeaveCase_ManageCaseGroupWhenAuthorized()
    {
        var conv = new StubConversationService();
        var groups = new RecordingGroupManager();
        using var hub = CreateHub(conv, groups, "conn-1");

        await hub.JoinCase(42);
        await hub.LeaveCase(42);

        Assert.Equal([42], conv.CheckedCaseIds);
        Assert.Equal([("conn-1", "case-42")], groups.Added);
        Assert.Equal([("conn-1", "case-42")], groups.Removed);
    }

    [Theory]
    [InlineData("not_found", "NOT_FOUND")]
    [InlineData("forbidden", "FORBIDDEN")]
    public async Task Hub_JoinCase_WhenAccessDenied_ThrowsExpectedHubException(string kind, string expectedCode)
    {
        var conv = new StubConversationService
        {
            OnJoin = _ => throw (kind == "not_found"
                ? (Exception)new NotFoundException("Not found")
                : new ForbiddenException("Forbidden")),
        };
        var groups = new RecordingGroupManager();
        using var hub = CreateHub(conv, groups, "conn-1");

        var ex = await Assert.ThrowsAsync<HubException>(() => hub.JoinCase(99));

        Assert.Equal(expectedCode, ex.Message);
        Assert.Empty(groups.Added);
    }

    [Fact]
    public async Task SignalRNotifier_SendsExpectedPayloads_AndSwallowsTransportFailures()
    {
        var hubContext = new RecordingHubContext();
        var sut = new SignalRHandoverNotifier(hubContext, NullLogger<SignalRHandoverNotifier>.Instance);
        var now = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
        var version = Guid.NewGuid();
        var message = new ConversationMessageDto(
            MessageId: 10,
            SenderId: 20,
            SenderName: "Exec",
            SenderRole: RoleNames.Executor,
            Content: "Death certificate attached",
            MessageType: nameof(MessageType.Text),
            Attachment: null,
            SentAt: now,
            IsRead: false,
            ReadAt: null);

        await sut.NotifyMessageReceivedAsync(7, message);
        await sut.NotifyMessagesReadAsync(7, 30, 3, now);
        await sut.NotifyCaseStatusChangedAsync(7, "Approved", version);

        Assert.Equal(["case-7", "case-7", "case-7"], hubContext.GroupsTargeted);
        Assert.Collection(
            hubContext.Proxy.Sent,
            call =>
            {
                Assert.Equal("MessageReceived", call.Method);
                Assert.Equal(7, call.Args[0]);
                Assert.Equal(message, call.Args[1]);
            },
            call =>
            {
                Assert.Equal("MessagesRead", call.Method);
                Assert.Equal(7, call.Args[0]);
                var payloadJson = System.Text.Json.JsonSerializer.Serialize(call.Args[1]);
                Assert.Contains("\"readerId\":30", payloadJson);
                Assert.Contains("\"markedCount\":3", payloadJson);
            },
            call =>
            {
                Assert.Equal("CaseStatusChanged", call.Method);
                Assert.Equal(7, call.Args[0]);
                var payloadJson = System.Text.Json.JsonSerializer.Serialize(call.Args[1]);
                Assert.Contains("\"status\":\"Approved\"", payloadJson);
                Assert.Contains(version.ToString(), payloadJson);
            });

        // Transport errors must not propagate back to committed service calls
        hubContext.Proxy.ThrowOnSend = new InvalidOperationException("SignalR connection dropped");
        await sut.NotifyCaseStatusChangedAsync(7, "In_Progress", Guid.NewGuid());
    }

    [Fact]
    public async Task ConversationService_EmitsRealtimeEvents_AfterCommit()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 20, Roles = [RoleNames.Executor] };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var conversations = new FakeConversationRepository(() => handovers.Documents);
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var notifRepo = new FakeNotificationRepository();
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var encryption = CreateEncryption();
        var realtime = new SpyHandoverRealtimeNotifier();

        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var executor = new User { UserId = 20, FullName = "Exec", Email = "exec@test.dev", Status = UserStatus.Active };
        var verifier = new User { UserId = 30, FullName = "Verifier", Email = "ver@test.dev", Status = UserStatus.Active };
        var vault = new Vault
        {
            VaultId = 1,
            OwnerId = 10,
            Owner = owner,
            VaultName = "Family Vault",
            Status = VaultStatus.UnderHandover,
        };
        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 1,
            VaultId = 1,
            Vault = vault,
            ExecutorId = 20,
            Executor = executor,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
        });
        var req = new HandoverRequest
        {
            RequestId = 1,
            VaultId = 1,
            Vault = vault,
            ExecutorId = 20,
            Executor = executor,
            CaseNumber = "HC-2026-RT01",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Pending_Legal,
            InitiatedAt = clock.UtcNow,
        };
        req.LegalVerifications.Add(new LegalVerification
        {
            VerificationId = 1,
            RequestId = 1,
            VerifierId = 30,
            Verifier = verifier,
            Round = 1,
            Status = LegalVerificationStatus.Pending,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            SubmittedAt = clock.UtcNow,
        });
        handovers.Requests.Add(req);

        var sut = new HandoverConversationService(
            handovers,
            conversations,
            verifications,
            new CaseAccessService(handovers, assignments, audit, tx),
            encryption,
            new InMemoryFileStorage(),
            new NotificationService(notifRepo),
            audit,
            tx,
            emails,
            currentUser,
            clock,
            realtime);

        var msg = await sut.SendMessageAsync(1, new SendConversationMessageRequest("Please check cert."));
        Assert.Single(realtime.MessagesReceived);
        Assert.Equal((1, msg.MessageId), (realtime.MessagesReceived[0].CaseId, realtime.MessagesReceived[0].Message.MessageId));

        // Executor reading own message -> MarkedCount == 0 -> no MessagesRead event
        var selfRead = await sut.MarkReadAsync(1);
        Assert.Equal(0, selfRead.MarkedCount);
        Assert.Empty(realtime.MessagesReadCalls);

        // Counterpart (LegalVerifier) marks read -> MarkedCount == 1 -> pushes MessagesRead
        currentUser.UserId = 30;
        currentUser.Roles = [RoleNames.LegalVerifier];
        var otherRead = await sut.MarkReadAsync(1);
        Assert.Equal(1, otherRead.MarkedCount);
        var readEvent = Assert.Single(realtime.MessagesReadCalls);
        Assert.Equal((1, 30, 1), (readEvent.CaseId, readEvent.ReaderId, readEvent.MarkedCount));
    }

    [Fact]
    public async Task LegalApprove_And_ExecutorRelease_EmitCaseStatusChangedEvents()
    {
        var clock = new FakeClock();
        var tx = new FakeTransactionManager();
        var currentUser = new FakeCurrentUser { UserId = 101, Roles = [RoleNames.LegalVerifier] };
        var handovers = new FakeHandoverRequestRepository(() => tx.SaveChangesCallCount);
        var assignments = new FakeExecutorAssignmentRepository(() => tx.SaveChangesCallCount);
        var verifications = new FakeLegalVerificationRepository();
        var vaults = new FakeVaultRepository();
        var notifRepo = new FakeNotificationRepository();
        var notifications = new NotificationService(notifRepo);
        var audit = new FakeAuditService();
        var emails = new FakeEmailDispatcher();
        var storage = new InMemoryFileStorage();
        var encryption = CreateEncryption();
        var protector = new AssetSecretProtector(encryption);
        var options = Options.Create(new HandoverOptions { CoolingOffHours = 0 });
        var signingKeys = new SigningKeyService(verifications, encryption, tx);
        var signatureService = new MockSignatureService(clock);
        var realtime = new SpyHandoverRealtimeNotifier();
        var caseAccess = new CaseAccessService(handovers, assignments, audit, tx);

        var owner = new User { UserId = 10, FullName = "Owner", Email = "owner@test.dev", Status = UserStatus.Active };
        var executor = new User { UserId = 20, FullName = "Executor", Email = "exec@test.dev", Status = UserStatus.Active };
        var verifier = new User { UserId = 101, FullName = "Verifier", Email = "ver@test.dev", Status = UserStatus.Active };
        var ben = new User { UserId = 30, FullName = "Ben", Email = "ben@test.dev", Status = UserStatus.Active };
        var vault = new Vault
        {
            VaultId = 1,
            OwnerId = 10,
            Owner = owner,
            VaultName = "Vault A",
            Status = VaultStatus.UnderHandover,
        };
        vaults.Vaults.Add(vault);
        vaults.Allocations.Add(new BeneficiaryAssignment
        {
            AssignmentId = 5,
            Asset = new DigitalAsset { AssetId = 1, VaultId = 1, AssetName = "Key", AssetType = "CryptoWallet", EncryptedPayload = [1] },
            AssetId = 1,
            BeneficiaryId = 30,
            Beneficiary = ben,
            Status = BeneficiaryAssignmentStatus.Active,
            Allocation = 100m,
        });
        assignments.Assignments.Add(new ExecutorAssignment
        {
            ExecutorAssignmentId = 1,
            VaultId = 1,
            Vault = vault,
            ExecutorId = 20,
            Executor = executor,
            Status = ExecutorAssignmentStatus.Active,
            AssignmentMethod = ExecutorAssignmentMethod.OwnerNominated,
        });

        var req = new HandoverRequest
        {
            RequestId = 1,
            VaultId = 1,
            Vault = vault,
            ExecutorId = 20,
            Executor = executor,
            CaseNumber = "HC-2026-RT02",
            RequestType = HandoverRequestType.ExecutorReport,
            Status = HandoverRequestStatus.Pending_Legal,
            InitiatedAt = clock.UtcNow,
        };
        var certKey = "hc/1/cert";
        var certBytes = "%PDF-1.7\ncert"u8.ToArray();
        storage.Add(certKey, encryption.Encrypt(certBytes, 20, "handover-document"));
        var certDoc = new HandoverDocument
        {
            HandoverDocumentId = 1,
            RequestId = 1,
            DocumentType = HandoverDocumentType.DeathCertificate,
            Status = HandoverDocumentStatus.Active,
            FileName = "cert.pdf",
            FileType = "application/pdf",
            StoragePath = certKey,
            Sha256 = FileValidationRules.ComputeSha256Hex(certBytes),
            SizeBytes = certBytes.Length,
            UploadedBy = 20,
        };
        req.HandoverDocuments.Add(certDoc);
        handovers.Documents.Add(certDoc);
        var lv = new LegalVerification
        {
            VerificationId = 1,
            RequestId = 1,
            Request = req,
            VerifierId = 101,
            Verifier = verifier,
            Round = 1,
            Status = LegalVerificationStatus.Pending,
            AssignmentMethod = VerifierAssignmentMethod.SystemRandom,
            SubmittedAt = clock.UtcNow,
        };
        req.LegalVerifications.Add(lv);
        handovers.Requests.Add(req);
        verifications.Verifications.Add(lv);

        var legalSvc = new LegalReviewService(
            handovers, verifications, vaults, signingKeys, signatureService, caseAccess, encryption,
            storage, notifications, audit, tx, emails, currentUser, clock, options, realtime);

        await legalSvc.ApproveAsync(1, new ApproveCaseRequest("Looks good"));

        currentUser.UserId = 20;
        currentUser.Roles = [RoleNames.Executor];
        var handoverSvc = new HandoverService(
            handovers, vaults, assignments, verifications, notifRepo, caseAccess,
            new ExecutorSelectionService(assignments, vaults, notifRepo, notifications, audit, new FakeRandomProvider(0), tx, emails, clock, options),
            new LegalVerifierAssignmentService(verifications, notifRepo, notifications, audit, new FakeRandomProvider(0), tx, clock, options),
            encryption, protector, storage, notifications, audit, tx, emails, currentUser,
            new FakeRandomProvider(0), clock, options, realtime);

        await handoverSvc.ReleaseCaseAsync(1, new ReleaseHandoverRequest("Releasing now"));

        Assert.Collection(
            realtime.StatusChanges,
            ev => Assert.Equal((1, "Approved"), (ev.CaseId, ev.Status)),
            ev => Assert.Equal((1, "In_Progress"), (ev.CaseId, ev.Status)));
    }

    [Fact]
    public async Task Host_NegotiateEndpoint_AllowsVercelCorsOriginWithCredentials_AndRequiresAuth()
    {
        var overrides = new Dictionary<string, string?>
        {
            ["Database:MigrateOnStartup"] = "false",
            ["Database:SeedDevData"] = "false",
            ["Cors:AllowedOrigins:0"] = "https://digital-vault-psi.vercel.app",
        };
        const string dummyConn =
            "Host=localhost;Port=1;Database=dv_never_connected;Username=unused;Password=unused;Timeout=1";
        await using var factory = new AuthApiFactory(
            dummyConn,
            new FixedTimeProvider(DateTime.UtcNow),
            new FakeEmailSender(),
            overrides,
            "Production",
            true);
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Post, "/hubs/handover-conversation/negotiate?negotiateVersion=1");
        request.Headers.Add("Origin", "https://digital-vault-psi.vercel.app");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("https://digital-vault-psi.vercel.app", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Equal("true", response.Headers.GetValues("Access-Control-Allow-Credentials").Single());
    }

    [Theory]
    [InlineData("/hubs/handover-conversation", "tok-123", "tok-123")]
    [InlineData("/hubs/handover-conversation/negotiate", "tok-456", "tok-456")]
    [InlineData("/api/v1/executor/cases", "tok-789", null)]
    public async Task JwtBearer_OnMessageReceived_ReadsAccessTokenQueryOnlyUnderHubs(
        string requestPath, string queryToken, string? expectedToken)
    {
        var configurator = new ConfigureJwtBearer(
            Options.Create(new JwtOptions
            {
                Issuer = "DigitalVault",
                Audience = "DigitalVault.Api",
                SigningKey = "0123456789abcdef0123456789abcdef",
            }),
            TimeProvider.System);

        var jwtOptions = new JwtBearerOptions();
        configurator.Configure(JwtBearerDefaults.AuthenticationScheme, jwtOptions);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = requestPath;
        httpContext.Request.QueryString = new QueryString($"?access_token={queryToken}");

        var scheme = new AuthenticationScheme(
            JwtBearerDefaults.AuthenticationScheme,
            JwtBearerDefaults.AuthenticationScheme,
            typeof(JwtBearerHandler));
        var msgContext = new MessageReceivedContext(httpContext, scheme, jwtOptions);

        await jwtOptions.Events.OnMessageReceived(msgContext);

        Assert.Equal(expectedToken, msgContext.Token);
    }

    private static EncryptionService CreateEncryption()
    {
        var kek = Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        return new EncryptionService(Options.Create(new EncryptionOptions
        {
            CurrentKekVersion = 1,
            Keks = new Dictionary<string, string> { ["1"] = kek },
        }));
    }

    private static HandoverConversationHub CreateHub(
        IHandoverConversationService conversations,
        IGroupManager groups,
        string connectionId)
        => new(conversations)
        {
            Context = new FakeHubCallerContext(connectionId),
            Groups = groups,
        };

    private sealed class StubConversationService : IHandoverConversationService
    {
        public List<int> CheckedCaseIds { get; } = [];
        public Action<int>? OnJoin { get; set; }

        public Task EnsureCanJoinConversationAsync(int caseId, CancellationToken ct = default)
        {
            CheckedCaseIds.Add(caseId);
            OnJoin?.Invoke(caseId);
            return Task.CompletedTask;
        }

        public Task<PagedResult<ConversationMessageDto>> GetMessagesAsync(int caseId, int page, int pageSize, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<ConversationMessageDto> SendMessageAsync(int caseId, SendConversationMessageRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<MarkConversationReadResultDto> MarkReadAsync(int caseId, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class SpyHandoverRealtimeNotifier : IHandoverRealtimeNotifier
    {
        public List<(int CaseId, ConversationMessageDto Message)> MessagesReceived { get; } = [];
        public List<(int CaseId, int ReaderId, int MarkedCount, DateTime ReadAt)> MessagesReadCalls { get; } = [];
        public List<(int CaseId, string Status, Guid Version)> StatusChanges { get; } = [];

        public Task NotifyMessageReceivedAsync(int caseId, ConversationMessageDto message, CancellationToken ct = default)
        {
            MessagesReceived.Add((caseId, message));
            return Task.CompletedTask;
        }

        public Task NotifyMessagesReadAsync(int caseId, int readerId, int markedCount, DateTime readAt, CancellationToken ct = default)
        {
            MessagesReadCalls.Add((caseId, readerId, markedCount, readAt));
            return Task.CompletedTask;
        }

        public Task NotifyCaseStatusChangedAsync(int caseId, string status, Guid version, CancellationToken ct = default)
        {
            StatusChanges.Add((caseId, status, version));
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingGroupManager : IGroupManager
    {
        public List<(string ConnectionId, string GroupName)> Added { get; } = [];
        public List<(string ConnectionId, string GroupName)> Removed { get; } = [];

        public Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Added.Add((connectionId, groupName));
            return Task.CompletedTask;
        }

        public Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            Removed.Add((connectionId, groupName));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHubCallerContext : HubCallerContext
    {
        public FakeHubCallerContext(string connectionId) => ConnectionId = connectionId;
        public override string ConnectionId { get; }
        public override string? UserIdentifier => "20";
        public override ClaimsPrincipal? User => null;
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() { }
    }

    private sealed class RecordingHubContext : IHubContext<HandoverConversationHub>
    {
        private readonly RecordingHubClients _clients = new();

        public List<string> GroupsTargeted => _clients.GroupsTargeted;
        public RecordingClientProxy Proxy => _clients.Proxy;

        public IHubClients Clients => _clients;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private sealed class RecordingHubClients : IHubClients
    {
        public List<string> GroupsTargeted { get; } = [];
        public RecordingClientProxy Proxy { get; } = new();

        public IClientProxy All => Proxy;
        public IClientProxy AllExcept(IReadOnlyList<string> excludedConnectionIds) => Proxy;
        public IClientProxy Client(string connectionId) => Proxy;
        public IClientProxy Clients(IReadOnlyList<string> connectionIds) => Proxy;
        public IClientProxy Group(string groupName)
        {
            GroupsTargeted.Add(groupName);
            return Proxy;
        }
        public IClientProxy GroupExcept(string groupName, IReadOnlyList<string> excludedConnectionIds) => Proxy;
        public IClientProxy Groups(IReadOnlyList<string> groupNames) => Proxy;
        public IClientProxy User(string userId) => Proxy;
        public IClientProxy Users(IReadOnlyList<string> userIds) => Proxy;
    }

    private sealed class RecordingClientProxy : IClientProxy
    {
        public Exception? ThrowOnSend { get; set; }
        public List<(string Method, object?[] Args)> Sent { get; } = [];

        public Task SendCoreAsync(string method, object?[] args, CancellationToken cancellationToken = default)
        {
            if (ThrowOnSend is not null)
            {
                throw ThrowOnSend;
            }

            Sent.Add((method, args));
            return Task.CompletedTask;
        }
    }
}
