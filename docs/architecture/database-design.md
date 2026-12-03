# Database Design — DigitalVault (Blueprint)

> ⚠️ **Thay thế một phần (01/12/2026):** model thực tế được scaffold từ DB `DigitalVaultDB` — khóa `int`, tên bảng `UPPER_SNAKE`, tên status theo DB, Beneficiary bắt buộc có tài khoản (Q1–Q4). Nguồn đúng hiện tại: `src/DigitalVault.DAL/Entities`, [database-review.md](../database/database-review.md) và [entity-flow-map.md](../database/entity-flow-map.md). Tài liệu này giữ lại làm tham chiếu cho các luật toàn vẹn (§6) và các bảng cần bổ sung.

> Trạng thái: **Approved — user chốt 01/12/2026** (Sprint 0). Chỉ là thiết kế; **chưa** tạo entity, DbContext, migration hay database.
> DBMS: SQL Server. ORM: EF Core code-first, Fluent API.

## 1. Nguyên tắc chung

| Chủ đề | Quy ước |
| --- | --- |
| Primary key | `Id uniqueidentifier`, giá trị sequential do EF Core sinh (giảm phân mảnh index). Ngoại lệ: `Roles.Id int`, `AuditLogs.Id bigint identity`, `SystemSettings.Key` |
| Tên | Bảng số nhiều PascalCase; FK dạng `<Entity>Id` |
| Thời gian | `datetime2(3)` UTC, hậu tố `At` |
| Enum/status | `nvarchar(30)` lưu tên enum (string conversion) + **CHECK constraint** danh sách giá trị |
| Tiền tệ/tỷ lệ | `decimal(5,2)` cho phần trăm phân bổ |
| Delete behaviour | Mặc định **Restrict** (không cascade) để không xóa mất lịch sử; chỉ cascade với bảng con thuần kỹ thuật (ví dụ `UserRoles` khi xóa role chưa dùng) |
| Concurrency | ~~`RowVersion rowversion`~~ → **`Guid ConcurrencyStamp` do app sinh** (user chốt 01/12/2026, portable PostgreSQL) trên bảng có cạnh tranh ghi: `Vaults`, `DigitalAssets`, `AssetAllocations`, `ExecutorAssignments`, `HandoverCases` |
| Audit columns | `CreatedAt`, `UpdatedAt` (+ `CreatedByUserId` khi cần biết ai tạo); tự set trong `SaveChangesAsync` override |
| Soft delete | `IsDeleted bit`, `DeletedAt` + global query filter cho: `Vaults`, `DigitalAssets`, `Beneficiaries`. Các bảng khác dùng **Status** (Revoked/Removed/Superseded) thay vì xóa. `Users` không bao giờ xóa cứng |
| Append-only | `AuditLogs`, `CaseStatusHistory`, `LegalReviews` — không có update/delete trong code |

## 2. Danh sách entity

### 2.1 Identity & Access

**Users**

| Column | Type | Null | Ghi chú |
| --- | --- | --- | --- |
| Id | uniqueidentifier | N | PK |
| Email | nvarchar(256) | N | Lưu dạng normalized lower-case; **UNIQUE** |
| EmailConfirmed | bit | N | |
| FullName | nvarchar(150) | N | |
| PhoneEncrypted | varbinary(512) | Y | Mã hóa AES-GCM (PII) |
| PasswordHash | nvarchar(512) | Y | Null với tài khoản chỉ Google |
| SecurityStamp | nvarchar(64) | N | Đổi khi đổi mật khẩu/role/2FA ⇒ vô hiệu token |
| Status | nvarchar(30) | N | `PendingVerification`, `Active`, `Locked`, `Disabled` |
| TwoFactorEnabled | bit | N | |
| FailedLoginCount | int | N | |
| LockoutEndAt | datetime2 | Y | |
| LastLoginAt | datetime2 | Y | |
| CreatedAt / UpdatedAt | datetime2 | N | |

**Roles** — `Id int` PK, `Name nvarchar(30)` UNIQUE. Seed cố định: `Owner`, `Beneficiary`, `Executor`, `LegalVerifier`, `Admin`. **Không có Staff.**

**UserRoles** — PK (`UserId`, `RoleId`), `AssignedAt`, `AssignedByUserId` (null = hệ thống).

**ExternalLogins** — `Id`, `UserId` FK, `Provider nvarchar(30)`, `ProviderSubject nvarchar(255)`, `LinkedAt`. UNIQUE (`Provider`, `ProviderSubject`).

**RefreshTokens** — `Id`, `UserId` FK, `TokenHash char(64)` UNIQUE, `FamilyId uniqueidentifier`, `ExpiresAt`, `CreatedAt`, `CreatedByIp nvarchar(45)`, `UserAgent nvarchar(256)`, `RevokedAt`, `RevokedReason nvarchar(50)`, `ReplacedByTokenId`. Index (`UserId`, `RevokedAt`), (`FamilyId`).

**OtpChallenges** — `Id`, `UserId` FK null (null khi đăng ký chưa có user), `Email`, `Purpose` (`EmailVerification`, `LoginTwoFactor`, `PasswordReset`, `BeneficiaryStepUp`, `AssetSecretStepUp`), `CodeHash char(64)`, `ExpiresAt`, `AttemptCount`, `MaxAttempts`, `ConsumedAt`, `StepUpValidUntil` (cho step-up), `CreatedAt`, `CreatedByIp`. Index (`UserId`, `Purpose`, `ConsumedAt`).

**UserTwoFactors** — PK/FK `UserId` (1–1 với Users), `Method` (`Totp`, `Email`), `TotpSecretEncrypted varbinary(256)` null, `RecoveryCodesHash nvarchar(max)` null (JSON các hash), `EnabledAt`, `LastUsedTimeStep bigint` (chống replay TOTP).

**ProfessionalProfiles** (cho Executor / LegalVerifier) — PK/FK `UserId`, `ProfessionType` (`Executor`, `LegalVerifier`), `LicenseNumber nvarchar(50)` null, `Organization nvarchar(150)` null, `MaxActiveCases int` (mặc định từ SystemSettings), `IsAcceptingCases bit`, `VerifiedByAdminId`, `VerifiedAt`, `CreatedAt`, `UpdatedAt`.

### 2.2 Vault & Asset

**Vaults** — `Id`, `OwnerId` FK Users, `Name nvarchar(100)`, `Description nvarchar(500)` null, `Status` (`Draft`, `Active`, `UnderHandover`, `Released`, `Closed`), `ActivatedAt`, `IsDeleted`, `DeletedAt`, `CreatedAt`, `UpdatedAt`, `RowVersion`. Index (`OwnerId`, `Status`). UNIQUE (`OwnerId`, `Name`) WHERE `IsDeleted = 0`.

**VaultKeys** (*đã thay bằng `ENCRYPTION_KEYS` theo tài sản, ADR-08*; DEK theo vault) — `Id`, `VaultId` FK, `WrappedKey varbinary(256)`, `KekVersion int`, `Algorithm nvarchar(20)` = `AES-256-GCM`, `Status` (`Active`, `Retired`), `CreatedAt`, `RetiredAt`. Filtered UNIQUE (`VaultId`) WHERE `Status = 'Active'`.

**DigitalAssets** — `Id`, `VaultId` FK, `Name nvarchar(100)`, `Category` (`BankAccount`, `Cryptocurrency`, `EmailAccount`, `SocialMedia`, `CloudStorage`, `Credential`, `Document`, `Other`), `Description nvarchar(1000)` null (không nhạy cảm), `EncryptedPayload varbinary(max)` null (JSON bí mật: username, password, seed phrase, ghi chú… đã mã hóa), `VaultKeyId` FK (DEK dùng để mã hóa), `Status` (`Active`, `Archived`), `IsDeleted`, `DeletedAt`, `CreatedAt`, `UpdatedAt`, `RowVersion`. Index (`VaultId`, `Status`).

**AssetDocuments** — `Id`, `AssetId` FK, `OriginalFileName nvarchar(255)` (đã sanitize), `ContentType nvarchar(100)`, `SizeBytes bigint`, `Sha256 char(64)`, `StorageKey nvarchar(100)` (tên ngẫu nhiên, **không trả ra API**), `VaultKeyId` FK, `UploadedByUserId` FK, `Status` (`Active`, `Removed`), `UploadedAt`, `RemovedAt`. Index (`AssetId`, `Status`).

### 2.3 Beneficiary

**Beneficiaries** (người thụ hưởng do Owner khai báo trong một vault) — `Id`, `VaultId` FK, `FullName nvarchar(150)`, `Email nvarchar(256)`, `Relationship nvarchar(50)`, `PhoneEncrypted varbinary(512)` null, `LinkedUserId` FK Users null, `Status` (`Invited`, `Linked`, `Removed`), `InvitationTokenHash char(64)` null, `InvitationExpiresAt` null, `InvitedAt`, `LinkedAt`, `IsDeleted`, `CreatedAt`, `UpdatedAt`.
- Filtered UNIQUE (`VaultId`, `Email`) WHERE `IsDeleted = 0`.
- Rule: `LinkedUserId` ≠ `Vaults.OwnerId` (kiểm tra ở service).

**AssetAllocations** — `Id`, `AssetId` FK, `BeneficiaryId` FK, `Percentage decimal(5,2)`, `Note nvarchar(500)` null, `Status` (`Active`, `Revoked`), `CreatedAt`, `UpdatedAt`, `RowVersion`.
- CHECK `Percentage > 0 AND Percentage <= 100`.
- Filtered UNIQUE (`AssetId`, `BeneficiaryId`) WHERE `Status = 'Active'`.
- Tổng `Percentage` Active theo `AssetId` ≤ 100 — kiểm tra trong service trong transaction có cập nhật `DigitalAssets.RowVersion` (xem §6).
- Beneficiary và Asset phải cùng Vault (kiểm tra ở service).

### 2.4 Executor & Proof of life

**ExecutorAssignments** — `Id`, `VaultId` FK, `ExecutorUserId` FK Users, `Method` (`OwnerNominated`, `SystemRandom`, `AdminReassigned`), `Status` (`PendingAcceptance`, `Active`, `Declined`, `Revoked`, `Replaced`, `Completed`), `CandidatePoolSize int` null (chỉ khi random), `AssignedByUserId` null (null = System), `AssignedAt`, `RespondedAt`, `EndedAt`, `EndReason nvarchar(500)`, `RowVersion`.
- **Filtered UNIQUE (`VaultId`) WHERE `Status IN ('PendingAcceptance','Active')`** ⇒ mỗi vault tối đa 1 assignment hiệu lực.
- Index (`ExecutorUserId`, `Status`) — đếm caseload, danh sách phân công.
- Không bao giờ xóa: lịch sử assignment là dữ liệu audit.

**ProofOfLifeSettings** — PK/FK `OwnerId`, `IntervalDays int` (mặc định 90), `GraceDays int` (mặc định 30), `LastConfirmedAt`, `NextDueAt`, `Status` (`Active`, `Warning`, `Triggered`, `Paused`), `ReminderCount int`, `UpdatedAt`. CHECK `IntervalDays BETWEEN 7 AND 365`, `GraceDays BETWEEN 1 AND 90`. Index (`Status`, `NextDueAt`) cho job.

### 2.5 Handover

**HandoverCases** — `Id`, `CaseNumber nvarchar(20)` UNIQUE (ví dụ `HC-2026-000123`, hiển thị), `VaultId` FK, `TriggerSource` (`ExecutorReport`, `ProofOfLifeOverdue`, `AdminOpened`), `Status` (xem `handover-workflow.md`), `ExecutorAssignmentId` FK, `LegalVerifierUserId` FK Users null, `OpenedByUserId` null, `OpenedAt`, `ExecutorAcceptDeadline`, `SubmittedAt`, `DecidedAt`, `ReleasedAt`, `ClosedAt`, `CancelReason nvarchar(1000)` null, `RowVersion`.
- **Filtered UNIQUE (`VaultId`) WHERE `Status NOT IN ('Rejected','Cancelled','Completed')`** ⇒ mỗi vault chỉ 1 case đang mở.
- Index (`LegalVerifierUserId`, `Status`), (`Status`, `ExecutorAcceptDeadline`).

**HandoverDocuments** — `Id`, `CaseId` FK, `DocumentType` (`DeathCertificate`, `SupportingEvidence`, `AdditionalInformation`, `CompletionReport`), `OriginalFileName`, `ContentType`, `SizeBytes`, `Sha256`, `StorageKey`, `KekVersion` (file bằng chứng mã hóa bằng key hệ thống, không phải DEK của Owner), `UploadedByUserId` FK, `ReviewRound int`, `Status` (`Active`, `Superseded`), `UploadedAt`. Index (`CaseId`, `DocumentType`, `Status`).

**LegalReviews** (append-only) — `Id`, `CaseId` FK, `Round int`, `ReviewerUserId` FK, `SubmittedAt`, `SubmissionNote nvarchar(2000)` null, `Decision` (`Pending`, `Approved`, `Rejected`, `AdditionalInfoRequested`), `Comment nvarchar(2000)` null, `DecidedAt` null. UNIQUE (`CaseId`, `Round`).

**CaseStatusHistory** (append-only) — `Id bigint identity`, `CaseId` FK, `FromStatus` null, `ToStatus`, `Action nvarchar(50)`, `ActorUserId` null (null = System), `Reason nvarchar(1000)` null, `OccurredAt`. Index (`CaseId`, `OccurredAt`).

**BeneficiaryAccessGrants** — `Id`, `CaseId` FK, `BeneficiaryId` FK, `AllocationId` FK, `AssetId` FK (denormalized để query nhanh), `UserId` FK Users null (người thụ hưởng đã liên kết), `Status` (`Granted`, `Received`, `Revoked`), `GrantedAt`, `FirstAccessedAt`, `ReceivedAt`, `ReceiptNote nvarchar(2000)` null, `RevokedAt`.
- UNIQUE (`CaseId`, `AllocationId`).
- Index (`UserId`, `Status`) — truy vấn chính của Beneficiary.
- **Là nguồn quyền duy nhất** để Beneficiary xem asset/document. Chỉ được tạo khi case chuyển `Approved → Released`.

### 2.6 Notification, Audit, Settings

**Notifications** — `Id`, `RecipientUserId` FK, `Type nvarchar(50)`, `Title nvarchar(200)`, `Body nvarchar(1000)`, `RelatedEntityType nvarchar(50)` null, `RelatedEntityId uniqueidentifier` null, `IsRead`, `ReadAt`, `CreatedAt`. Index (`RecipientUserId`, `IsRead`, `CreatedAt DESC`). Không chứa dữ liệu nhạy cảm.

**AuditLogs** (append-only) — `Id bigint identity`, `OccurredAt`, `ActorUserId` null, `ActorRoles nvarchar(100)` null, `Action nvarchar(60)` (ví dụ `Handover.DeathCertificateUploaded`), `EntityType nvarchar(50)`, `EntityId uniqueidentifier` null, `Outcome` (`Success`, `Denied`, `Failed`), `IpAddress nvarchar(45)`, `UserAgent nvarchar(256)`, `CorrelationId nvarchar(64)`, `Details nvarchar(4000)` null (JSON tóm tắt, **không secret**). Index (`EntityType`, `EntityId`), (`ActorUserId`, `OccurredAt`), (`Action`, `OccurredAt`).

**SystemSettings** — PK `Key nvarchar(100)`, `Value nvarchar(500)`, `UpdatedAt`, `UpdatedByUserId`. Ví dụ: `Executor.MaxActiveCases`, `Executor.AcceptSlaDays`, `ProofOfLife.DefaultIntervalDays`, `ProofOfLife.DefaultGraceDays`, `Release.CoolingOffHours`.

## 3. ERD

```mermaid
erDiagram
    Users ||--o{ UserRoles : has
    Roles ||--o{ UserRoles : grants
    Users ||--o{ ExternalLogins : links
    Users ||--o{ RefreshTokens : owns
    Users ||--o{ OtpChallenges : requests
    Users ||--o| UserTwoFactors : configures
    Users ||--o| ProfessionalProfiles : "has (Executor/LegalVerifier)"
    Users ||--o| ProofOfLifeSettings : "confirms alive"

    Users ||--o{ Vaults : owns
    Vaults ||--o{ VaultKeys : "encrypted by"
    Vaults ||--o{ DigitalAssets : contains
    DigitalAssets ||--o{ AssetDocuments : attaches
    Vaults ||--o{ Beneficiaries : declares
    Users |o--o{ Beneficiaries : "linked account"
    DigitalAssets ||--o{ AssetAllocations : "allocated in"
    Beneficiaries ||--o{ AssetAllocations : receives

    Vaults ||--o{ ExecutorAssignments : "assigned to"
    Users ||--o{ ExecutorAssignments : "acts as executor"

    Vaults ||--o{ HandoverCases : "handed over by"
    ExecutorAssignments ||--o{ HandoverCases : handles
    Users |o--o{ HandoverCases : "legal verifier"
    HandoverCases ||--o{ HandoverDocuments : includes
    HandoverCases ||--o{ LegalReviews : "reviewed in"
    HandoverCases ||--o{ CaseStatusHistory : tracks
    HandoverCases ||--o{ BeneficiaryAccessGrants : releases
    AssetAllocations ||--o{ BeneficiaryAccessGrants : "granted via"
    Beneficiaries ||--o{ BeneficiaryAccessGrants : "granted to"

    Users ||--o{ Notifications : receives
    Users |o--o{ AuditLogs : performs

    Users {
        guid Id PK
        string Email UK
        bool EmailConfirmed
        string FullName
        bytes PhoneEncrypted
        string PasswordHash
        string SecurityStamp
        string Status
        bool TwoFactorEnabled
        datetime LockoutEndAt
    }
    Roles {
        int Id PK
        string Name UK
    }
    UserRoles {
        guid UserId PK, FK
        int RoleId PK, FK
        datetime AssignedAt
    }
    ExternalLogins {
        guid Id PK
        guid UserId FK
        string Provider
        string ProviderSubject
    }
    RefreshTokens {
        guid Id PK
        guid UserId FK
        string TokenHash UK
        guid FamilyId
        datetime ExpiresAt
        datetime RevokedAt
    }
    OtpChallenges {
        guid Id PK
        guid UserId FK
        string Purpose
        string CodeHash
        datetime ExpiresAt
        int AttemptCount
        datetime ConsumedAt
    }
    UserTwoFactors {
        guid UserId PK, FK
        string Method
        bytes TotpSecretEncrypted
    }
    ProfessionalProfiles {
        guid UserId PK, FK
        string ProfessionType
        int MaxActiveCases
        bool IsAcceptingCases
    }
    ProofOfLifeSettings {
        guid OwnerId PK, FK
        int IntervalDays
        int GraceDays
        datetime LastConfirmedAt
        datetime NextDueAt
        string Status
    }
    Vaults {
        guid Id PK
        guid OwnerId FK
        string Name
        string Status
        bool IsDeleted
        bytes RowVersion
    }
    VaultKeys {
        guid Id PK
        guid VaultId FK
        bytes WrappedKey
        int KekVersion
        string Status
    }
    DigitalAssets {
        guid Id PK
        guid VaultId FK
        guid VaultKeyId FK
        string Name
        string Category
        bytes EncryptedPayload
        string Status
        bytes RowVersion
    }
    AssetDocuments {
        guid Id PK
        guid AssetId FK
        string OriginalFileName
        string ContentType
        string Sha256
        string StorageKey
        string Status
    }
    Beneficiaries {
        guid Id PK
        guid VaultId FK
        guid LinkedUserId FK
        string FullName
        string Email
        string Status
    }
    AssetAllocations {
        guid Id PK
        guid AssetId FK
        guid BeneficiaryId FK
        decimal Percentage
        string Status
        bytes RowVersion
    }
    ExecutorAssignments {
        guid Id PK
        guid VaultId FK
        guid ExecutorUserId FK
        string Method
        string Status
        int CandidatePoolSize
        datetime AssignedAt
    }
    HandoverCases {
        guid Id PK
        string CaseNumber UK
        guid VaultId FK
        guid ExecutorAssignmentId FK
        guid LegalVerifierUserId FK
        string TriggerSource
        string Status
        bytes RowVersion
    }
    HandoverDocuments {
        guid Id PK
        guid CaseId FK
        string DocumentType
        guid UploadedByUserId FK
        string Sha256
        string Status
    }
    LegalReviews {
        guid Id PK
        guid CaseId FK
        int Round
        guid ReviewerUserId FK
        string Decision
        string Comment
    }
    CaseStatusHistory {
        long Id PK
        guid CaseId FK
        string FromStatus
        string ToStatus
        guid ActorUserId FK
        datetime OccurredAt
    }
    BeneficiaryAccessGrants {
        guid Id PK
        guid CaseId FK
        guid BeneficiaryId FK
        guid AllocationId FK
        guid AssetId FK
        guid UserId FK
        string Status
    }
    Notifications {
        guid Id PK
        guid RecipientUserId FK
        string Type
        bool IsRead
        datetime CreatedAt
    }
    AuditLogs {
        long Id PK
        guid ActorUserId FK
        string Action
        string EntityType
        guid EntityId
        string Outcome
        datetime OccurredAt
    }
    SystemSettings {
        string Key PK
        string Value
    }
```

## 4. Enums / statuses

| Enum | Giá trị |
| --- | --- |
| UserStatus | PendingVerification, Active, Locked, Disabled |
| RoleName | Owner, Beneficiary, Executor, LegalVerifier, Admin |
| VaultStatus | Draft, Active, UnderHandover, Released, Closed |
| AssetCategory | BankAccount, Cryptocurrency, EmailAccount, SocialMedia, CloudStorage, Credential, Document, Other |
| AssetStatus | Active, Archived |
| DocumentStatus | Active, Removed / Superseded |
| BeneficiaryStatus | Invited, Linked, Removed |
| AllocationStatus | Active, Revoked |
| ExecutorAssignmentMethod | OwnerNominated, SystemRandom, AdminReassigned |
| ExecutorAssignmentStatus | PendingAcceptance, Active, Declined, Revoked, Replaced, Completed |
| ProofOfLifeStatus | Active, Warning, Triggered, Paused |
| HandoverTriggerSource | ExecutorReport, ProofOfLifeOverdue, AdminOpened |
| HandoverCaseStatus | PendingExecutorAcceptance, CollectingEvidence, PendingLegalReview, AdditionalInfoRequested, Approved, Released, Completed, Rejected, Cancelled |
| HandoverDocumentType | DeathCertificate, SupportingEvidence, AdditionalInformation, CompletionReport |
| LegalDecision | Pending, Approved, Rejected, AdditionalInfoRequested |
| AccessGrantStatus | Granted, Received, Revoked |
| OtpPurpose | EmailVerification, LoginTwoFactor, PasswordReset, BeneficiaryStepUp, AssetSecretStepUp |
| AuditOutcome | Success, Denied, Failed |

## 5. Sensitive data

| Dữ liệu | Cách lưu |
| --- | --- |
| Mật khẩu | `PasswordHasher<T>` (PBKDF2) — không bao giờ lưu plain/encrypted |
| Refresh token, OTP, invitation token | SHA-256 / HMAC-SHA256 hash; giá trị gốc chỉ gửi cho client/email một lần |
| TOTP secret, số điện thoại | AES-256-GCM với key hệ thống (KEK version) |
| Asset secrets (`EncryptedPayload`) | AES-256-GCM với **DEK của tài sản** (`ENCRYPTION_KEYS`, ADR-08); DEK được wrap bằng KEK (envelope). Format: `version(1) | nonce(12) | tag(16) | ciphertext` |
| File asset | Mã hóa bằng DEK tài sản (AES-256-GCM, AAD gắn asset và storage key), lưu trong PostgreSQL (bảng `STORED_FILES`, khóa `StorageKey` ngẫu nhiên, không phải thư mục ngoài); DB lưu SHA-256 bản gốc để kiểm toàn vẹn. Tổng dung lượng mỗi Owner tối đa 100 MB (kể cả file đã thu hồi) |
| File bằng chứng bàn giao | Mã hóa bằng key hệ thống (không phụ thuộc DEK Owner) |
| KEK | Chỉ trong secrets (User Secrets/env/Key Vault), có version để xoay |
| Không lưu | CCCD/số định danh (không cần cho MVP — giảm rủi ro PII), nội dung OTP, mật khẩu Google |

## 6. Integrity, transactions & concurrency

| Invariant | Cơ chế |
| --- | --- |
| Email user duy nhất | UNIQUE index; bắt `DbUpdateException` ⇒ 409 |
| 1 executor assignment hiệu lực / vault | Filtered UNIQUE + transaction khi random/nominate |
| 1 case đang mở / vault | Filtered UNIQUE; mở case đồng thời ⇒ 1 bên thắng, bên kia 409 |
| Tổng phân bổ ≤ 100% / asset | Trong transaction: đọc tổng Active → kiểm tra → ghi allocation **và** cập nhật `DigitalAssets.UpdatedAt` (đổi RowVersion). Hai request song song ⇒ một bên `DbUpdateConcurrencyException` ⇒ 409 |
| Không sửa vault/asset/allocation khi `UnderHandover`/`Released` | Kiểm tra status vault + RowVersion |
| Chuyển trạng thái case không bị ghi đè | `HandoverCases.RowVersion`; 2 quyết định pháp lý đồng thời ⇒ 1 thành công, 1 nhận 409 |
| Approve → tạo grants đầy đủ | Một transaction: cập nhật case, LegalReview, CaseStatusHistory, BeneficiaryAccessGrants, Vault.Status, AuditLog, Notifications |
| Random executor công bằng & không trùng | Transaction `Serializable` (hoặc `UPDLOCK` trên vault) khi đếm caseload + chèn assignment |
| Audit không mất | AuditLog thêm vào cùng `SaveChangesAsync` với thay đổi nghiệp vụ |

Mặc định isolation `READ COMMITTED` + optimistic concurrency (RowVersion). Chỉ nâng `Serializable` cho random assignment.

> ✅ **Đã chốt (R8):** bật `READ_COMMITTED_SNAPSHOT ON` cho database (đọc không chặn ghi, giảm deadlock); vẫn dùng `rowversion` để chống ghi đè.

## 7. EF Core configuration strategy

- Tất cả nằm trong **`DigitalVault.DAL`** (Data Access Layer): entity trong `Entities/`, enum trong `Enums/`, `AppDbContext` trong `Context/`, mỗi entity một `IEntityTypeConfiguration<T>` trong `Configurations/`, migrations trong `Migrations/`, seed trong `Seed/`.
- BLL chỉ truy cập dữ liệu qua **repository theo nhóm nghiệp vụ** (`IVaultRepository`, `IHandoverCaseRepository`…) và `IUnitOfWork`; các invariant ở §6 được BLL điều phối (transaction, kiểm tra rule), còn DAL đảm bảo bằng constraint/index/rowversion.
- `HasConversion<string>()` + `HasMaxLength(30)` cho enum; `ToTable(t => t.HasCheckConstraint(...))` cho status/range.
- `IsRowVersion()` cho RowVersion; `HasQueryFilter(e => !e.IsDeleted)` cho soft delete.
- `OnDelete(DeleteBehavior.Restrict)` mặc định qua convention trong `ConfigureConventions`/vòng lặp model.
- `HasIndex(...).IsUnique().HasFilter("...")` cho filtered unique index.
- `SaveChangesAsync` override: set `CreatedAt/UpdatedAt` từ `IClock`, chặn Update/Delete trên entity append-only (ném exception).
- Seed qua `HasData` chỉ cho dữ liệu tĩnh (Roles, SystemSettings mặc định). Admin đầu tiên tạo bằng seeder đọc từ secrets (không hard-code mật khẩu).

## 8. Migration strategy

1. Sprint 1: migration `InitialCreate` cho Identity + AuditLog + SystemSettings + Roles seed.
2. Mỗi sprint thêm migration theo module, tên mô tả (`AddVaultsAndAssets`, `AddHandoverWorkflow`).
3. Review SQL sinh ra (`dotnet ef migrations script`) trước khi apply; `database-designer` + `code-reviewer` review migration.
4. Không sửa migration đã apply vào DB dùng chung; sửa bằng migration mới.
5. Production/demo: apply bằng script idempotent (`--idempotent`), không auto-migrate khi startup.
6. Không có database thật nào được tạo ở Sprint 0.
