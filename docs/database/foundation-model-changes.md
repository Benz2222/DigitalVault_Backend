# Foundation model changes (Q5) — implementation spec

> ✅ **Trạng thái (01/12/2026): đã implement và kiểm chứng.** Build 0 warning/0 lỗi; **260/260 test pass** (model + LocalDB), chạy lặp 2 lần ổn định, không sót DB test. Code review lần 1: 1 High + 2 Medium → đã sửa:
> - `CK_EXECUTOR_ASSIGNMENTS_CandidatePoolSize` thêm `IS NOT NULL` (trước đó `NULL` lọt qua vì CHECK chỉ chặn FALSE).
> - `required` cho `DocumentType`, `AssignmentMethod`, `RequestType` (quên set = lỗi compile, không lặng lẽ thành `DeathCertificate`/`OwnerNominated`).
> - Hook chặn `Guid` bắt buộc = `Guid.Empty` (ví dụ `RefreshToken.FamilyId`), tự gán `AuditLog.Timestamp`, kiểm tra `CreatedAt` bất biến trước khi đổi gì; `SetExpectedConcurrencyStamp` cho repository; `SqlDialect.And` bọc ngoặc; `ENCRYPTION_KEYS.EncryptedKey` → `byte[]`.

> Thiết kế: `database-designer` (01/12/2026). Duyệt: Tech Lead + user. Phạm vi: nhóm "Nền tảng" trong [database-review.md](database-review.md) §6.1.
> Quyết định user: concurrency = **ConcurrencyStamp (Guid) do app sinh**; khóa mã hóa **theo tài sản** (`ENCRYPTION_KEYS(AssetId, KeyVersion)`), hướng dẫn bàn giao cấp kho mã hóa bằng khóa hệ thống.
> Từ nay **model EF trong dự án là nguồn chuẩn (code-first)**; scaffold đã dùng một lần, không scaffold lại. Không tạo migration ở vòng này; model được kiểm chứng bằng test LocalDB (`EnsureCreated`). DB SQL Server của user không bị sửa (model sẽ lệch DB đó — chấp nhận cho tới migration PostgreSQL đầu tiên).

## 1. Quyết định

| Chủ đề | Quyết định |
| --- | --- |
| Concurrency | `Guid ConcurrencyStamp` NOT NULL, `IsConcurrencyToken().ValueGeneratedNever()`, sinh mới mỗi lần Modified trong hook SaveChanges. Portable SQL Server/PostgreSQL. API `version` = chuỗi Guid. **Không dùng `ExecuteUpdate`/`ExecuteDelete`/raw SQL trên entity có stamp hoặc append-only** |
| Status/type | Enum trong `DAL/Enums`, **tên member = đúng chuỗi DB** (`HandoverRequestStatus.Pending_Legal`), lưu `HasConversion<string>()`. CHECK sinh từ `Enum.GetNames<T>()`. DTO của BLL trả `string`, không lộ enum DAL ra API |
| SQL đặc thù provider | Chỉ trong `Context/SqlDialect.cs` (CHECK + filter). Filter chỉ dùng `IN`, `=`, `<>`, `IS [NOT] NULL` nối `AND` (giới hạn filtered index của SQL Server). Tên ≤ 63 ký tự (giới hạn PostgreSQL) |
| Default DB | Bỏ **toàn bộ** `HasDefaultValueSql`/`HasDefaultValue`; app set giá trị (hook set `CreatedAt/UpdatedAt` UTC; BLL set phần còn lại) |
| Thời gian | `TimeProvider` (BCL) inject vào context; `UtcDateTimeConverter` cho mọi `DateTime`/`DateTime?` (ghi: Local → lỗi, Unspecified → Utc; đọc: Kind=Utc) |
| Delete behaviour | Mọi FK `Restrict`, trừ cascade kỹ thuật USERS → {AUTHENTICATIONS, TWO_FACTOR_AUTHS, REFRESH_TOKENS, USER_ROLES}; self-FK refresh token `NoAction`. Khai báo `.OnDelete(...)` tường minh cho mọi quan hệ |
| Khóa mã hóa | Theo tài sản. Ciphertext envelope: `formatVersion(1) | keyVersion(4) | nonce(12) | tag(16) | ciphertext`; tìm khóa theo `(AssetId, KeyVersion)` |
| Role seed | `HasData` cho 5 role (Id 1 Admin, 2 Owner, 3 Executor, 4 Beneficiary, 5 LegalVerifier — giống DB hiện có) |
| T4 templates | Xóa `CodeTemplates/EFCore/*.t4`; giữ `dotnet-tools.json` + `EFCore.Design` (cho migration sau) |

## 2. File mới

- `DAL/Entities/Abstractions/`: `IHasConcurrencyStamp { Guid ConcurrencyStamp }`, `IHasCreatedAt`, `IHasUpdatedAt`, `IAppendOnly` (namespace `DigitalVault.DAL.Entities`).
  - CreatedAt+UpdatedAt: User, Authentication, TwoFactorAuth, Vault, DigitalAsset, BeneficiaryAssignment, HandoverDocument, ProofOfLife, Conversation. Chỉ CreatedAt: EncryptionKey, Notification, PaymentTransaction, SubscriptionPlan, RefreshToken. Append-only: AuditLog.
  - ConcurrencyStamp: Vault, DigitalAsset, BeneficiaryAssignment, ExecutorAssignment, HandoverRequest, HandoverCase, LegalVerification, **Authentication, TwoFactorAuth, ProofOfLife, RefreshToken**.
- `DAL/Enums/` (namespace `DigitalVault.DAL.Enums`):

| Enum | Cột | Members | Cột DB |
| --- | --- | --- | --- |
| UserStatus | USERS.Status | PendingVerification, Active, Locked, Disabled | varchar(20) |
| VaultStatus | DIGITAL_VAULTS.Status | Draft, Active, UnderHandover, Released, Closed | varchar(20) |
| AssetStatus | DIGITAL_ASSETS.Status | Active, Revoked | varchar(20) |
| AssetDocumentStatus | ASSET_DOCUMENTS.Status | Active, Revoked | varchar(20) |
| AssetDocumentType | ASSET_DOCUMENTS.DocumentType | Will, OwnershipProof, Other | varchar(30) |
| BeneficiaryAssignmentStatus | BENEFICIARY_ASSIGNMENTS.Status | Active, Revoked | varchar(20) |
| ExecutorAssignmentStatus | EXECUTOR_ASSIGNMENTS.Status | Pending, Active, Declined, Revoked, Replaced, Completed | varchar(20) |
| ExecutorAssignmentMethod | EXECUTOR_ASSIGNMENTS.AssignmentMethod | OwnerNominated, SystemRandom, AdminReassigned | varchar(20) |
| HandoverRequestStatus | HANDOVER_REQUESTS.Status | Pending_Executor, Draft, Pending_Legal, Additional_Info, Approved, In_Progress, Completed, Rejected, Declined, Cancelled | varchar(20) |
| HandoverRequestType | HANDOVER_REQUESTS.RequestType | Manual, ExecutorReport, DeadManSwitch, AdminOpened | varchar(20) |
| HandoverCaseStatus | HANDOVER_CASES.Status | Pending, In_Progress, Completed, Received, Cancelled | varchar(20) |
| HandoverDocumentType | HANDOVER_DOCUMENTS.DocumentType | DeathCertificate, SupportingEvidence, AdditionalInformation, CompletionReport | varchar(30) |
| HandoverDocumentStatus | HANDOVER_DOCUMENTS.Status | Active, Superseded | varchar(20) |
| LegalVerificationStatus | LEGAL_VERIFICATIONS.Status | Pending, Approved, Rejected, Additional_Info | varchar(20) |
| ProofOfLifeStatus | PROOF_OF_LIFE.Status | Active, Warning, Triggered, Paused | varchar(20) |
| TwoFactorMethod | TWO_FACTOR_AUTHS.Method | Email, Totp | varchar(20) |
| RefreshTokenRevokedReason | REFRESH_TOKENS.RevokedReason | Rotated, Logout, ReuseDetected, PasswordChanged, AdminRevoked | varchar(30) |

  - `StatusSets.cs`: `OpenExecutorAssignment = {Pending, Active}`; `OpenHandoverRequest = {Pending_Executor, Draft, Pending_Legal, Additional_Info, Approved, In_Progress}`; `TerminalHandoverRequest = {Completed, Rejected, Declined, Cancelled}`.
  - Các cột kiểu status khác (BENEFICIARY_RECEIPTS, DIGITAL_SIGNATURES, ENCRYPTION_KEYS.Status, AUDIT_LOGS.Result, CONVERSATIONS.Type, MESSAGES.MessageType, NOTIFICATIONS.Type, USER_SUBSCRIPTIONS, PAYMENT_TRANSACTIONS) **giữ `string`, chưa CHECK** — làm ở sprint dùng tới.
- `DAL/Context/SqlDialect.cs` (internal sealed): `For(providerName)` (SqlServer `[x]`, Npgsql `"x"`, khác → `NotSupportedException`); `Col`, `In(column, values)`, `In<TEnum>`, `InEnum<TEnum>`, `Eq`, `NotEq`, `IsNull`, `IsNotNull`, `Gt`, `Gte`, `Range(column, exclusiveMin, inclusiveMax)` (invariant culture), static `And`, `Or`. Validate identifier `^[A-Za-z_][A-Za-z0-9_]*$`, value `^[A-Za-z0-9_]+$`. Dùng: `var sql = SqlDialect.For(Database.ProviderName);` đầu `OnModelCreating`; cột truyền `nameof(Entity.Prop)`.
- `DAL/Context/UtcDateTimeConverter.cs`: đăng ký trong `ConfigureConventions` cho `DateTime` và `DateTime?`.

## 3. Thay đổi theo bảng

(✚ thêm · ✎ đổi · ✖ bỏ; mọi default DB đều bỏ; mọi Status/Type đổi sang enum + `CK_<TABLE>_<Col>`.)

| Bảng | Thay đổi |
| --- | --- |
| USERS | ✖ `IdentityNumber`. Navigation `Authentications` → `Authentication? Authentication` (1–1); `ProofOfLives` → `ProofOfLife? ProofOfLife` (1–1) |
| AUTHENTICATIONS | 1–1 `HasOne(User).WithOne(Authentication)`, Cascade; `UQ_AUTHENTICATIONS_UserId`; ✚ stamp |
| TWO_FACTOR_AUTHS | ✖ `Secret`; ✚ `SecretEncrypted byte[]?` `HasMaxLength(256)`; ✚ `LastUsedTimeStep long?`; `Method` enum; `CK_TWO_FACTOR_AUTHS_SecretEncrypted = Or(NotEq(Method,'Totp'), IsNotNull(SecretEncrypted))`; `UQ_TWO_FACTOR_AUTHS_UserId_Method`; Cascade; ✚ stamp |
| RefreshTokens → **REFRESH_TOKENS** | ✖ `Token`, `IsRevoked`, `ReplacedByToken`, `UpdatedAt`. ✚ `TokenHash` char(64) (`HasMaxLength(64).IsFixedLength().IsUnicode(false)`) + `UQ_REFRESH_TOKENS_TokenHash`; ✚ `FamilyId Guid` + `IX_REFRESH_TOKENS_FamilyId`; ✚ `RevokedAt?`; ✚ `RevokedReason` enum? + `CK_REFRESH_TOKENS_Revoked` (cả hai null hoặc cả hai có); ✚ `ReplacedByTokenId int?` self-FK `NoAction` + `UQ_REFRESH_TOKENS_ReplacedByTokenId` filter `IS NOT NULL`; Cascade từ USERS; ✚ stamp |
| DIGITAL_VAULTS (`Vault`) | `Status` enum; ✚ `HandoverInstructionsEncrypted byte[]?` (varbinary(max)); ✚ stamp; FK Owner Restrict |
| DIGITAL_ASSETS | `Status` enum; ✚ `EncryptedPayload byte[]?`, ✚ `HandoverInstructionsEncrypted byte[]?`; ✚ stamp; FK Vault Restrict |
| ENCRYPTION_KEYS | `IX_AssetId` → `UQ_ENCRYPTION_KEYS_AssetId_KeyVersion`; FK Restrict |
| ASSET_DOCUMENTS | ✚ `DocumentType` enum varchar(30); ✚ `Sha256` char(64); ✚ `SizeBytes long` + `CK_..._SizeBytes > 0`; `Status` enum; `IsEncrypted` initializer `= true`; FK Restrict |
| HANDOVER_DOCUMENTS | ✚ `DocumentType`, ✚ `Status` enum; ✚ `Sha256`, ✚ `SizeBytes` (> 0); ✚ `ReviewRound int` (≥ 0); `IsEncrypted = true`; `UQ_HANDOVER_DOCUMENTS_RequestId_ActiveDeathCertificate (RequestId)` filter `DocumentType='DeathCertificate' AND Status='Active'`; FK Restrict |
| BENEFICIARY_ASSIGNMENTS | `Status` enum; `CK_..._Allocation` (> 0 và ≤ 100); `HasPrecision(5,2)` (tương tự `Amount`, `Price` → `HasPrecision(18,2)`); ✚ stamp; `UQ_BENEFICIARY_ASSIGNMENTS_AssetId_BeneficiaryId_Active` filter `Status='Active'`; FK Restrict |
| EXECUTOR_ASSIGNMENTS | ✚ `AssignmentMethod` enum; ✚ `CandidatePoolSize int?` + CK (SystemRandom ⇒ ≥ 1, khác ⇒ null); ✚ `AssignedByUserId int?` FK USERS Restrict (null = System); ✚ `RespondedAt?`, `EndedAt?`, `EndReason nvarchar(500)?`; `Status` enum; ✚ stamp; `UQ_EXECUTOR_ASSIGNMENTS_VaultId_Open` filter `Status IN (StatusSets.OpenExecutorAssignment)`; FK Restrict |
| HANDOVER_REQUESTS | `Status`, `RequestType` enum; ✚ stamp; `UQ_HANDOVER_REQUESTS_VaultId_Open` filter `Status IN (StatusSets.OpenHandoverRequest)`; FK Restrict |
| HANDOVER_CASES | `Status` enum; ✚ stamp; `UQ_HANDOVER_CASES_RequestId_AssignmentId` (thay `IX_RequestId`); FK Restrict |
| LEGAL_VERIFICATIONS | `Status` enum; ✚ stamp; FK Restrict |
| BENEFICIARY_RECEIPTS | `UQ_BENEFICIARY_RECEIPTS_HandoverId` (mỗi case một người thụ hưởng → một biên nhận; thay `IX_HandoverId`); FK Restrict |
| PROOF_OF_LIFE | `Status` enum; 1–1 `UQ_PROOF_OF_LIFE_UserId`; FK Restrict; ✚ stamp; bỏ default 30/14 (BLL set 90/30 theo R6) |
| AUDIT_LOGS | `IAppendOnly`; FK UserId SetNull → Restrict |
| Khác | CONVERSATIONS.RequestId, MESSAGES.(ConversationId, SenderId), DIGITAL_SIGNATURES.(VerificationId, SignerId), NOTIFICATIONS.(UserId, HandoverId), PAYMENT_TRANSACTIONS.(UserId, SubscriptionId), USER_SUBSCRIPTIONS.(UserId, PlanId), USER_ROLES.RoleId → Restrict. USER_ROLES.UserId giữ Cascade |
| ROLES | `HasData` 5 role |

## 4. Hook SaveChanges (`AppDbContext.Custom.cs`)

- Ctor: `AppDbContext(DbContextOptions<AppDbContext> options, TimeProvider? timeProvider = null)` (public, trong `AppDbContext.cs`) và `protected AppDbContext(DbContextOptions options, TimeProvider? timeProvider = null)`; `_timeProvider = timeProvider ?? TimeProvider.System`. `AddDataAccess` thêm `TryAddSingleton(TimeProvider.System)`.
- Override `SaveChanges(bool)` và `SaveChangesAsync(bool, CancellationToken)` → `ApplySaveRules()`:
  1. `DetectChanges()` nếu bật auto-detect.
  2. Guard trước khi đổi gì: entry `IAppendOnly` Modified/Deleted → `InvalidOperationException("<Entity> is append-only")`.
  3. `now = _timeProvider.GetUtcNow().UtcDateTime`.
  4. Added: stamp `Guid.Empty` → `NewGuid()`; `CreatedAt == default` → now; `UpdatedAt == default` → `CreatedAt`; mọi `DateTime` non-nullable còn `default` → `InvalidOperationException("<Entity>.<Prop> was not set")`.
  5. Modified: `CreatedAt` bị đánh dấu sửa → throw; `UpdatedAt` chưa đánh dấu sửa → now; stamp: `CurrentValue = Guid.NewGuid()` (không đụng `OriginalValue`).
- `internal void TouchConcurrency(IHasConcurrencyStamp e)` → đánh dấu stamp Modified (dùng cho "touch parent", ví dụ tổng phân bổ).
- Repository kiểm tra version từ client: set `OriginalValue = clientVersion`.
- Thay comment đầu file: model code-first, là nguồn chuẩn.
- Khi thay thế bản ghi "đang mở" (assignment/allocation): kết thúc bản cũ + `SaveChangesAsync` rồi mới thêm bản mới, cùng một `ITransactionManager` operation (EF không hiểu filtered unique nên có thể INSERT trước UPDATE).

## 5. Kiểm thử bắt buộc (tester)

- **Model (không DB):** M1 chỉ đúng 4 cascade + self-FK NoAction; M2 stamp đúng 11 bảng; M3 không còn default/`sysdatetime`; M4 enum có converter string, độ dài đủ, mọi `CK_*` đúng SQL; M5 mọi `UQ_*` đúng cột/filter; M6 cột đã bỏ/bảng `REFRESH_TOKENS`; M7 tên ≤ 63 ký tự; M8 `SqlDialect` (SQL Server + Npgsql, từ chối ký tự lạ, provider lạ); M9 `StatusSets` phủ đủ và không giao nhau; role seed 5 dòng.
- **LocalDB:** I1 CHECK (status sai, Allocation 0/-1/100.01 bị chặn, 0.01/100 được; SizeBytes 0); I2–I8 các unique/filtered unique và 1–1 (vi phạm → `DataConflictException`); I9 Restrict chặn xóa bằng chứng, xóa user chỉ có auth/2FA/token/role thì cascade; I10 concurrency (2 context cùng sửa → `DataConcurrencyException`, touch parent); I11 hook thời gian với `TimeProvider` cố định; I12 AuditLog append-only; I13 đọc ra Kind=Utc, ghi Local bị từ chối; I14 75 test cũ vẫn pass.

## 6. Ngoài phạm vi vòng này

OTP/Google, index composite (P1), bảng B3–B18, CHECK cho các cột status phụ, phân loại lỗi PostgreSQL trong `UnitOfWork` (khi chuyển provider).

## 7. Thay đổi schema sau nền tảng

| Ngày | Migration | Thay đổi |
| --- | --- | --- |
| 03/12/2026 | `AddStoredFiles` | Thêm bảng **`STORED_FILES`** (`StorageKey` varchar(64) PK, `Content` bytea NOT NULL, `CreatedAt` timestamptz). Không FK (dùng chung được cho document của asset và giấy chứng tử), entity `StoredFile` là `IAppendOnly`. `ASSET_DOCUMENTS.StoragePath` giữ khóa ngẫu nhiên trỏ tới `StorageKey` (không phải đường dẫn file). Truy cập qua `IFileStorage` (DAL, ghi cùng transaction với metadata). Đã duyệt bởi user (Owner đợt 2) |
