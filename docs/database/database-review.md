# Đánh giá database DigitalVaultDB

> Ngày: 01/12/2026 · Nguồn: database `DigitalVaultDB` trên `.\SQLEXPRESS` (SQL Server 2025 Express, compatibility 170). Chỉ đọc metadata, **không sửa database**.
> Đối chiếu với đặc tả đề tài [`docs/requirements/project-requirements.md`](../requirements/project-requirements.md) và nghiệp vụ đã chốt trong `docs/architecture/` (roles, random Executor, chỉ Executor nộp giấy chứng tử, Beneficiary chỉ truy cập sau khi duyệt…).
> Danh sách entity theo từng luồng: [entity-flow-map.md](entity-flow-map.md).

## 1. Kết luận nhanh

Database **đủ làm nền** cho đồ án: đã chuẩn hóa, mọi quan hệ đều có FK, mọi cột FK đều có index, có unique cho `USERS.Email` và `ROLES.RoleName`, 5 role đúng nghiệp vụ (không có Staff), thời gian dùng `datetime2` UTC-friendly.

Nhưng **chưa đủ an toàn cho các luật nghiệp vụ quan trọng**. Có 6 vấn đề mức **Cao** cần sửa trước khi viết các luồng bàn giao:

1. Không có CHECK constraint cho bất kỳ cột `Status` nào.
2. Không có cột concurrency (`rowversion`) ở bảng nào → 2 quyết định cùng lúc có thể ghi đè nhau.
3. Thiếu unique cho các bất biến nghiệp vụ (1 Executor hiệu lực/kho, 1 hồ sơ mở/kho, 1 phân bổ hiệu lực/(tài sản, người thụ hưởng)…).
4. `ON DELETE CASCADE` trên các bảng bằng chứng/pháp lý → xóa kho hoặc hồ sơ là mất luôn lịch sử thẩm định.
5. Dữ liệu nhạy cảm lưu dạng thô: `RefreshTokens.Token`, `USERS.IdentityNumber` (CCCD), `TWO_FACTOR_AUTHS.Secret`; và **không có cột nào để lưu bí mật của tài sản** (mật khẩu, seed phrase…) dạng mã hóa.
6. `HANDOVER_DOCUMENTS` không có `DocumentType` → DB không phân biệt được giấy chứng tử với bằng chứng khác (luật "chỉ Executor nộp giấy chứng tử" phải dựa vào trường này).

Đối chiếu thêm với **đặc tả đề tài**: DB chưa có chỗ cho 6 yêu cầu — hướng dẫn bàn giao của Owner (EXE-2, mức Cao, B14), loại tài liệu di chúc/giấy tờ sở hữu (OWN-4, B13), khóa ký của LegalVerifier (LEG-3, B15), KYC (BEN-2, B16), cảnh báo bảo mật (ADM-2, B17), cấu hình tích hợp (ADM-4, B18); kênh trao đổi theo hồ sơ (EXE-5) dùng được `CONVERSATIONS`/`MESSAGES` nhưng thiếu file đính kèm (B11).

Chi tiết và đề xuất sửa ở §4. Các quyết định cần bạn chốt ở §6.

## 2. Tổng quan schema

| Nhóm | Bảng | Số dòng hiện tại |
| --- | --- | --- |
| Danh tính & bảo mật | `USERS`, `ROLES`, `USER_ROLES`, `AUTHENTICATIONS`, `TWO_FACTOR_AUTHS`, `RefreshTokens` | ROLES = 5, còn lại 0 |
| Kho & tài sản | `DIGITAL_VAULTS`, `DIGITAL_ASSETS`, `ASSET_DOCUMENTS`, `ENCRYPTION_KEYS` | 0 |
| Thụ hưởng & thi hành | `BENEFICIARY_ASSIGNMENTS`, `EXECUTOR_ASSIGNMENTS` | 0 |
| Bàn giao & pháp lý | `HANDOVER_REQUESTS`, `HANDOVER_CASES`, `HANDOVER_DOCUMENTS`, `LEGAL_VERIFICATIONS`, `DIGITAL_SIGNATURES`, `BENEFICIARY_RECEIPTS` | 0 |
| Còn sống | `PROOF_OF_LIFE` | 0 |
| Thông báo & nhật ký | `NOTIFICATIONS`, `AUDIT_LOGS` | 0 |
| Gói dịch vụ (phase sau) | `SUBSCRIPTION_PLANS`, `USER_SUBSCRIPTIONS`, `PAYMENT_TRANSACTIONS` | PLANS = 1 (gói miễn phí) |
| Trao đổi theo hồ sơ (EXE-5) | `CONVERSATIONS`, `MESSAGES` | 0 |

Tổng: 26 bảng (25 entity + bảng nối `USER_ROLES`). Khóa chính `int IDENTITY` (riêng `AUDIT_LOGS`, `MESSAGES`, `PAYMENT_TRANSACTIONS` là `bigint`). Database chưa có dữ liệu nghiệp vụ → **đây là thời điểm rẻ nhất để sửa schema**.

```mermaid
erDiagram
    USERS ||--o{ USER_ROLES : has
    ROLES ||--o{ USER_ROLES : grants
    USERS ||--o{ AUTHENTICATIONS : "login (1-N!)"
    USERS ||--o{ TWO_FACTOR_AUTHS : "2FA"
    USERS ||--o{ RefreshTokens : sessions
    USERS ||--o{ PROOF_OF_LIFE : "alive check"
    USERS ||--o{ DIGITAL_VAULTS : owns
    DIGITAL_VAULTS ||--o{ DIGITAL_ASSETS : "contains (CASCADE)"
    DIGITAL_ASSETS ||--o{ ASSET_DOCUMENTS : "files (CASCADE)"
    DIGITAL_ASSETS ||--o{ ENCRYPTION_KEYS : "keys (CASCADE)"
    DIGITAL_ASSETS ||--o{ BENEFICIARY_ASSIGNMENTS : "allocated (CASCADE)"
    USERS ||--o{ BENEFICIARY_ASSIGNMENTS : "beneficiary"
    DIGITAL_VAULTS ||--o{ EXECUTOR_ASSIGNMENTS : "executor (CASCADE)"
    USERS ||--o{ EXECUTOR_ASSIGNMENTS : "acts as"
    DIGITAL_VAULTS ||--o{ HANDOVER_REQUESTS : "handed over"
    USERS ||--o{ HANDOVER_REQUESTS : "executor"
    HANDOVER_REQUESTS ||--o{ HANDOVER_CASES : "per allocation (CASCADE)"
    BENEFICIARY_ASSIGNMENTS ||--o{ HANDOVER_CASES : "allocation"
    HANDOVER_REQUESTS ||--o{ HANDOVER_DOCUMENTS : "evidence (CASCADE)"
    HANDOVER_REQUESTS ||--o{ LEGAL_VERIFICATIONS : "reviews (CASCADE)"
    LEGAL_VERIFICATIONS ||--o{ DIGITAL_SIGNATURES : "signed (CASCADE)"
    HANDOVER_CASES ||--o{ BENEFICIARY_RECEIPTS : "receipt (CASCADE)"
    USERS ||--o{ NOTIFICATIONS : receives
    HANDOVER_CASES |o--o{ NOTIFICATIONS : "about"
    USERS |o--o{ AUDIT_LOGS : performs
    USERS ||--o{ USER_SUBSCRIPTIONS : subscribes
    SUBSCRIPTION_PLANS ||--o{ USER_SUBSCRIPTIONS : plan
    USER_SUBSCRIPTIONS |o--o{ PAYMENT_TRANSACTIONS : pays
    HANDOVER_REQUESTS |o--o{ CONVERSATIONS : "chat (CASCADE)"
    CONVERSATIONS ||--o{ MESSAGES : "(CASCADE)"
```

## 3. Điểm tốt (giữ nguyên)

- **Chuẩn hóa hợp lý**: tách `AUTHENTICATIONS` (mật khẩu, khóa đăng nhập) khỏi `USERS` (hồ sơ); role là bảng + bảng nối nhiều-nhiều nên một người vừa là Owner vừa là Beneficiary được.
- **FK đầy đủ** cho mọi quan hệ; **index trên mọi cột FK**.
- **Unique** `USERS.Email`, `ROLES.RoleName`, `RefreshTokens.Token`.
- **Mô hình bàn giao 2 tầng hợp lý**: `HANDOVER_REQUESTS` (hồ sơ cấp kho, gắn Executor) → `HANDOVER_CASES` (mỗi phân bổ của từng người thụ hưởng). `HANDOVER_CASES` dùng được làm "quyền truy cập" của Beneficiary (tương đương `BeneficiaryAccessGrant` trong blueprint).
- `LEGAL_VERIFICATIONS` là bảng riêng, nhiều vòng thẩm định cho một hồ sơ → hỗ trợ "yêu cầu bổ sung → nộp lại".
- `PROOF_OF_LIFE` có `FrequencyDays`, `GracePeriodDays`, `NextPingDue`, `MissedCount` → đủ cho dead-man switch.
- Default hợp lý: `Status` có giá trị mặc định, `CreatedAt` = `sysdatetime()`, `Allocation decimal(5,2)`.
- Seed 5 role đúng: Admin, Owner, Executor, Beneficiary, LegalVerifier — **không có Staff**.

## 4. Vấn đề và đề xuất

Mức độ: **Cao** = phá vỡ luật nghiệp vụ/bảo mật · **Trung bình** = gây lỗi hoặc thiếu dữ liệu khi làm luồng · **Thấp** = chất lượng/hiệu năng.

### 4.1 Toàn vẹn dữ liệu

| # | Mức | Vấn đề | Ảnh hưởng | Đề xuất |
| --- | --- | --- | --- | --- |
| D1 | Cao | **Không có CHECK constraint** nào. Mọi cột `Status` (`varchar(20)`), `RequestType`, `Method`, `Allocation` nhận giá trị tùy ý | Gõ sai status (`Aproved`) là hồ sơ "biến mất" khỏi workflow; `Allocation` âm hoặc > 100 | Thêm CHECK cho từng cột status theo danh sách ở §5; `CHECK (Allocation > 0 AND Allocation <= 100)` |
| D2 | Cao | **Không có `rowversion`** ở bảng nào | 2 LegalVerifier/2 tab cùng approve–reject, 2 request cùng sửa phân bổ → bản ghi sau đè bản ghi trước, không ai biết | Thêm `RowVersion rowversion` cho `DIGITAL_VAULTS`, `DIGITAL_ASSETS`, `BENEFICIARY_ASSIGNMENTS`, `EXECUTOR_ASSIGNMENTS`, `HANDOVER_REQUESTS`, `HANDOVER_CASES`, `LEGAL_VERIFICATIONS` (hạ tầng transaction đã sẵn sàng bắt lỗi này → 409) |
| D3 | Cao | **Thiếu unique cho bất biến nghiệp vụ** | Một kho có 2 Executor hiệu lực; một kho có 2 hồ sơ bàn giao đang mở; cùng một người được phân bổ 2 lần trên 1 tài sản | Filtered unique index: `EXECUTOR_ASSIGNMENTS(VaultId) WHERE Status IN ('Pending','Active')`; `HANDOVER_REQUESTS(VaultId) WHERE Status NOT IN ('Completed','Rejected','Cancelled','Declined')`; `BENEFICIARY_ASSIGNMENTS(AssetId, BeneficiaryId) WHERE Status = 'Active'`; `BENEFICIARY_RECEIPTS(HandoverId, BeneficiaryId)`; `HANDOVER_CASES(RequestId, AssignmentId)` |
| D4 | Cao | **`ON DELETE CASCADE` trên dữ liệu bằng chứng**: `DIGITAL_VAULTS → DIGITAL_ASSETS → ASSET_DOCUMENTS / ENCRYPTION_KEYS / BENEFICIARY_ASSIGNMENTS`, `HANDOVER_REQUESTS → LEGAL_VERIFICATIONS → DIGITAL_SIGNATURES`, `HANDOVER_REQUESTS → HANDOVER_DOCUMENTS / HANDOVER_CASES → BENEFICIARY_RECEIPTS` | Một lệnh xóa kho/hồ sơ xóa luôn giấy chứng tử, kết quả thẩm định, chữ ký, biên nhận — mất bằng chứng pháp lý. Xóa `ENCRYPTION_KEYS` = mất vĩnh viễn khả năng giải mã | Đổi sang `NO ACTION`, không xóa cứng mà dùng `Status` (Closed/Revoked) — app đã thiết kế theo hướng này. Giữ CASCADE chỉ ở bảng kỹ thuật (`USER_ROLES`, `RefreshTokens`, `TWO_FACTOR_AUTHS`) |
| D5 | TB | Quan hệ 1–1 đang là 1–N: `AUTHENTICATIONS.UserId`, `TWO_FACTOR_AUTHS.UserId`, `PROOF_OF_LIFE.UserId` chỉ có index thường | Một user có 2 mật khẩu / 2 cấu hình 2FA / 2 lịch điểm danh → code phải đoán bản nào đúng | Đổi index thành **unique** (hoặc unique theo `(UserId, Method)` cho 2FA) |
| D6 | TB | Tổng phân bổ ≤ 100%/tài sản không thể ràng buộc bằng CHECK | Vượt 100% khi 2 request song song | Kiểm tra ở BLL trong transaction + `rowversion` của `DIGITAL_ASSETS` (D2) |
| D7 | TB | `HANDOVER_CASES.AssignmentId` không đảm bảo phân bổ thuộc đúng kho của `HANDOVER_REQUESTS.VaultId` | Hồ sơ kho A có thể trỏ tới phân bổ của kho B | Kiểm tra ở BLL khi tạo case (không cần đổi schema) |

### 4.2 Bảo mật & dữ liệu nhạy cảm

| # | Mức | Vấn đề | Đề xuất |
| --- | --- | --- | --- |
| S1 | Cao | `RefreshTokens.Token nvarchar(500)` và `ReplacedByToken` lưu **token gốc** | Ai đọc được DB (backup, SQL injection) là chiếm được phiên. Lưu **SHA-256 hash** (`TokenHash char(64)` unique), thêm `FamilyId`, `RevokedAt`, `RevokedReason` để phát hiện token bị dùng lại |
| S2 | Cao | `USERS.IdentityNumber nvarchar(max)` (CCCD) dạng thô | Theo R9 đã chốt **không lưu CCCD** ở MVP → xóa cột (hoặc nếu giữ thì `varbinary` mã hóa AES-GCM, độ dài cố định) |
| S3 | Cao | `TWO_FACTOR_AUTHS.Secret nvarchar(255)` | Secret TOTP phải **mã hóa ở tầng ứng dụng** (AES-GCM); đổi sang `varbinary(256)`. Thêm `LastUsedTimeStep bigint` chống dùng lại mã TOTP |
|  |  | **Trạng thái: đã làm (02/12/2026)** | Cột `SecretEncrypted bytea` (AES-256-GCM, KEK có phiên bản, AAD gắn user + mục đích) và `LastUsedTimeStep bigint` đã có từ nền tảng; luồng TOTP dùng chúng ở migration code `AddTwoFactorSessionsAndExternalLogins`, thêm bảng `TWO_FACTOR_RECOVERY_CODES` (HMAC) và `LOGIN_CHALLENGES`. Review 02/12/2026 bổ sung: `FailedCount int NOT NULL DEFAULT 0` + `LockedUntil` (khóa đoán mã 5 lần/15 phút) và unique index có điều kiện `UQ_TWO_FACTOR_AUTHS_UserId_Enabled` (`WHERE IsEnabled`) cho "tối đa một phương thức bật"; `REFRESH_TOKENS.SecurityStamp uuid NULL` (null = hàng cũ, bị refresh từ chối). Cùng migration `AddTwoFactorSessionsAndExternalLogins` (chưa áp lên DB nào nên được tạo lại, không phải migration thứ tư) |
| S4 | Cao | **Không có chỗ lưu bí mật của tài sản**: `DIGITAL_ASSETS` chỉ có `Description nvarchar(max)` | Người dùng sẽ gõ mật khẩu/seed phrase vào `Description` dạng thô. Thêm `EncryptedPayload varbinary(max) NULL` + `KeyId`/`KeyVersion` trỏ tới `ENCRYPTION_KEYS`; `Description` chỉ cho mô tả không nhạy cảm |
| S5 | TB | `ENCRYPTION_KEYS.EncryptedKey nvarchar(max)`, gắn theo **tài sản**; không ràng buộc "1 key Active/tài sản" | Dùng `varbinary`; filtered unique `(AssetId) WHERE Status='Active'`. (Blueprint dùng key theo kho — theo tài sản cũng chấp nhận được, nhưng cần nhất quán) |
| S6 | TB | `ASSET_DOCUMENTS` / `HANDOVER_DOCUMENTS` lưu `StoragePath nvarchar(500)` nhưng **không có hash/kích thước** | Thêm `Sha256 char(64)`, `SizeBytes bigint` để kiểm tra toàn vẹn file; `StoragePath` chỉ là khóa ngẫu nhiên, không bao giờ trả ra API |
| S7 | TB | Không có bảng lưu OTP/challenge → phải giữ trong RAM (giới hạn của repo tham khảo: restart là mất, không chạy được nhiều instance) | Thêm bảng `OTP_CHALLENGES` (CodeHash, Purpose, ExpiresAt, AttemptCount, ConsumedAt) |
|  |  | **Trạng thái: đã làm (02/12/2026)** | Bảng `OTP_CHALLENGES` (migration `AddAuthOtpAndSecurityStamp`): `OtpChallengeId`, `UserId` FK (Cascade — bảng kỹ thuật), `Purpose` (5 giá trị, CHECK), `CodeHash char(64)` = HMAC-SHA256 (khóa server, gắn user + purpose), `ExpiresAt`, `AttemptCount` (CHECK >= 0), `ConsumedAt`, `CreatedAt`, `ConcurrencyStamp`; index `(UserId, Purpose)`. Số lần thử tối đa / hạn / cooldown nằm ở cấu hình `Otp:*`, không lưu trong bảng |
| S8 | TB | Không có bảng liên kết Google (`provider`, `sub`) | Nhận diện Google chỉ bằng email → rủi ro khi email đổi chủ. Thêm `EXTERNAL_LOGINS(UserId, Provider, ProviderSubject UNIQUE)` |
|  |  | **Trạng thái: đã làm (02/12/2026)** | Bảng `EXTERNAL_LOGINS` (migration `AddTwoFactorSessionsAndExternalLogins`): `UserId` FK Cascade, `Provider`, `ProviderSubject`, `CreatedAt`; unique `(Provider, ProviderSubject)` và `(UserId, Provider)` |
| S9 | Thấp | `USERS` thiếu `EmailConfirmed`, `SecurityStamp` | Cần để chặn đăng nhập khi chưa xác minh email và vô hiệu JWT cũ khi đổi mật khẩu/role |
|  |  | **Trạng thái: đã làm (02/12/2026)** | `USERS.SecurityStamp uuid NOT NULL` (JWT claim `sstamp`, đổi khi cần vô hiệu token). Không thêm cột `EmailConfirmed`: `UserStatus.PendingVerification` là trạng thái "chưa xác minh email", `Active` sau khi xác minh |
| S10 | Thấp | Khóa `int IDENTITY` dễ đoán | Không phải lỗ hổng nếu mọi query đều kiểm tra quyền (bắt buộc theo CLAUDE.md). Xem quyết định Q2 |

### 4.3 Thiếu dữ liệu cho luật nghiệp vụ đã chốt

| # | Mức | Luật nghiệp vụ | Thiếu gì | Đề xuất |
| --- | --- | --- | --- | --- |
| B1 | Cao | **Chỉ Executor nộp giấy chứng tử**, phải audit | `HANDOVER_DOCUMENTS` không có `DocumentType`, `Status` | Thêm `DocumentType varchar(30)` (`DeathCertificate`, `SupportingEvidence`, `AdditionalInformation`, `CompletionReport`) + CHECK; `Status` (`Active`, `Superseded`). `UploadedBy` đã có |
| B2 | Cao | **Random Executor phải lưu để audit**, phân biệt Owner chỉ định hay hệ thống chọn | `EXECUTOR_ASSIGNMENTS` chỉ có `Status`, `AssignedAt` | Thêm `AssignmentMethod` (`OwnerNominated`/`SystemRandom`/`AdminReassigned`), `CandidatePoolSize`, `RespondedAt`, `EndedAt`, `EndReason` |
| B3 | TB | **Executor đủ điều kiện** (đã xác minh, còn nhận việc, giới hạn số hồ sơ) | Không có hồ sơ nghề nghiệp | Thêm `PROFESSIONAL_PROFILES(UserId PK, ProfessionType, MaxActiveCases, IsAcceptingCases, VerifiedAt, VerifiedBy)` hoặc tối thiểu thêm cột vào `USERS`. **Để tới phần Admin — xem §6.2** |
| B4 | TB | Executor **từ chối hồ sơ kèm lý do**; Owner **dừng hồ sơ** khi còn sống | `HANDOVER_REQUESTS` không có lý do/thời điểm từ chối/hủy | Thêm `DeclineReason`, `DeclinedAt`, `CancelReason`, `CancelledAt`, `CaseNumber` (mã hiển thị) |
| B5 | TB | **Lịch sử trạng thái** hồ sơ (ai chuyển, lúc nào, vì sao) | Chỉ có `AUDIT_LOGS` chung, thiếu cột chi tiết | Thêm `HANDOVER_STATUS_HISTORY(RequestId, FromStatus, ToStatus, ActorUserId, Reason, OccurredAt)` — hoặc mở rộng `AUDIT_LOGS` (B6) |
| B6 | TB | Audit đầy đủ | `AUDIT_LOGS` thiếu `Details`, `UserAgent`, `CorrelationId`; không chặn sửa/xóa | Thêm 3 cột; cấp quyền DB chỉ `INSERT/SELECT` cho user ứng dụng (hoặc trigger chặn UPDATE/DELETE) |
| B7 | TB | Beneficiary được **mời qua email, chưa cần tài khoản** (R3) | `BENEFICIARY_ASSIGNMENTS.BeneficiaryId` là FK bắt buộc tới `USERS` | Hoặc thêm bảng `BENEFICIARIES(VaultId, FullName, Email, LinkedUserId NULL, InvitationTokenHash…)` và cho phân bổ trỏ vào đó; hoặc đổi R3 về "bắt buộc có tài khoản" như repo tham khảo — xem Q3 |
| B8 | TB | Thông báo cho nhiều loại sự kiện (phân công, mời, cảnh báo còn sống) | `NOTIFICATIONS.HandoverId` chỉ trỏ được `HANDOVER_CASES` | Thay bằng `RelatedEntityType varchar(50)` + `RelatedEntityId int` (không FK) |
| B9 | Thấp | Cấu hình SLA/giới hạn do Admin chỉnh (R5, R10) | Không có bảng cấu hình | Thêm `SYSTEM_SETTINGS(Key PK, Value, UpdatedAt, UpdatedBy)` |
| B10 | Thấp | Chữ ký số: `DIGITAL_SIGNATURES` chỉ gắn `LEGAL_VERIFICATIONS` | Không ký được tài liệu Owner hay biên bản hoàn tất | Chấp nhận nếu chỉ LegalVerifier ký; nếu cần ký tài liệu khác thì đổi thành tham chiếu đa hình |
| B11 | TB | EXE-5 (đã đưa vào scope, G3): kênh trao đổi Executor ↔ LegalVerifier theo hồ sơ | `CONVERSATIONS` không có thành viên; `MESSAGES` không có file đính kèm | Quyền đọc suy ra từ hồ sơ (`CONVERSATIONS.RequestId` → Executor + verifier được giao); thêm cột `MESSAGES.HandoverDocumentId` NULL, không thêm bảng (§6.2). `CONVERSATION_PARTICIPANTS` chỉ cần khi có chat ngoài hồ sơ |
| B13 | TB | OWN-4: di chúc, giấy tờ sở hữu là loại tài liệu riêng | `ASSET_DOCUMENTS` không phân loại | Thêm `DocumentType varchar(30)` (`Will`, `OwnershipProof`, `Other`) + CHECK |
| B14 | Cao | EXE-2: Executor xem **hướng dẫn bàn giao** của Owner | Không có cột/bảng | Thêm `HandoverInstructionsEncrypted varbinary(max) NULL` vào `DIGITAL_VAULTS` và `DIGITAL_ASSETS` (mã hóa như dữ liệu tài sản); chỉ Executor được giao đọc khi hồ sơ đã mở |
| B15 | TB | LEG-2/LEG-3: ký xác nhận điện tử khi Approve, kiểm tra được | `DIGITAL_SIGNATURES` có `SignatureData`, `CertificateInfo` nhưng không có khóa công khai/thuật toán/hash nội dung đã ký | Thêm `Algorithm`, `SignedContentHash char(64)`; bảng `SIGNING_KEYS(UserId, PublicKey, PrivateKeyEncrypted, Algorithm, Status, CreatedAt)` cho khóa của LegalVerifier. Hệ thống ký thay verifier nên phải lưu cả khóa riêng, mã hóa bằng khóa hệ thống (KEK) |
| B16 | TB | BEN-2: KYC trước khi Beneficiary xem tài sản | Không có | Thêm `KYC_VERIFICATIONS(UserId, Provider, Status, ReferenceId, VerifiedAt)` (provider giả lập) |
| B17 | TB | ADM-2: cảnh báo truy cập bất thường | Không có | Thêm `SECURITY_ALERTS(Id, RuleCode, Severity, UserId NULL, VaultId NULL, Details, Status, CreatedAt, ResolvedBy, ResolvedAt)` |
| B18 | Thấp | ADM-4: quản lý tích hợp bên thứ ba | Không có | Thêm `INTEGRATION_SETTINGS(Code PK, Provider, IsEnabled, LastCheckedAt, LastCheckStatus)`; secret không lưu DB |
| B12 | Thấp | Thanh toán (phase sau) | `PAYMENT_TRANSACTIONS.TransactionCode` không unique → callback VNPay gửi 2 lần bị ghi 2 lần | Filtered unique `(PaymentMethod, TransactionCode) WHERE TransactionCode IS NOT NULL` |
|  |  | **Trạng thái: đã làm (08/12/2026)** | Migration `AddVnPaySubscriptions` | Filtered unique index `UQ_PAYMENT_TRANSACTIONS_Method_Code` `(PaymentMethod, TransactionCode) WHERE TransactionCode IS NOT NULL`; `TransactionCode` = `vnp_TxnRef` do server sinh. Kèm: `PAYMENT_TRANSACTIONS` thêm `PlanId` (FK, nullable cho hàng cũ), `ProviderTransactionNo`, `ProviderResponseCode`, `PaidAt`, `ExpiresAt`, `UpdatedAt`, `ConcurrencyStamp` + CHECK `Status` (`Pending/Success/Failed`); `USER_SUBSCRIPTIONS` thêm `ConcurrencyStamp` + CHECK `Status` (`Active/Expired`); unique `UQ_SUBSCRIPTION_PLANS_PlanName`; seed 2 gói Free/Premium |

### 4.4 Hiệu năng & quy ước

| # | Mức | Vấn đề | Đề xuất |
| --- | --- | --- | --- |
| P1 | TB | Thiếu index composite cho các truy vấn chính | `NOTIFICATIONS(UserId, IsRead, CreatedAt DESC)`; `HANDOVER_REQUESTS(ExecutorId, Status)`, `(VaultId, Status)`; `EXECUTOR_ASSIGNMENTS(ExecutorId, Status)`; `LEGAL_VERIFICATIONS(VerifierId, Status)`; `PROOF_OF_LIFE(Status, NextPingDue)`; `AUDIT_LOGS(EntityType, EntityId)`, `(Timestamp)`; `DIGITAL_VAULTS(OwnerId, Status)` |
| P2 | TB | `READ_COMMITTED_SNAPSHOT` đang **OFF** (R8 đã chốt bật) | `ALTER DATABASE DigitalVaultDB SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE;` |
| P3 | Thấp | Quy ước tên không đồng nhất: bảng `UPPER_SNAKE` nhưng `RefreshTokens` PascalCase (sinh bởi EF migration); không có bảng `__EFMigrationsHistory` | Đổi tên thành `REFRESH_TOKENS` khi sửa S1 cho đồng nhất |
| P4 | Thấp | Collation `SQL_Latin1_General_CP1_CI_AS`: các cột `varchar` không lưu được tiếng Việt có dấu | Cột hiển thị cho người dùng phải là `nvarchar` (hiện đã đúng: FullName, Title, Message, Comment…). Không đưa tiếng Việt vào cột `varchar` (Status, Action, Type) |
| P5 | Thấp | `nvarchar(max)` cho cột ngắn (`LEGAL_VERIFICATIONS.Comment`, `BENEFICIARY_RECEIPTS.ConfirmationNote`, `NOTIFICATIONS.Message`) | Giới hạn `nvarchar(2000)` để validate và index được |
| P6 | Thấp | `AUDIT_LOGS.Timestamp` dùng `sysdatetime()` (giờ máy chủ, không phải UTC) — tương tự mọi cột `CreatedAt` | Dùng `sysutcdatetime()` hoặc luôn set giá trị UTC từ ứng dụng (ứng dụng đã dùng `IClock` UTC) |

## 5. Danh sách giá trị status đề xuất cho CHECK (D1)

| Bảng.Cột | Giá trị (theo nghiệp vụ đã chốt + repo tham khảo) |
| --- | --- |
| `USERS.Status` | `PendingVerification`, `Active`, `Locked`, `Disabled` |
| `DIGITAL_VAULTS.Status` | `Draft`, `Active`, `UnderHandover`, `Released`, `Closed` |
| `DIGITAL_ASSETS.Status`, `ASSET_DOCUMENTS.Status` | `Active`, `Revoked` |
| `BENEFICIARY_ASSIGNMENTS.Status` | `Active`, `Revoked` |
| `EXECUTOR_ASSIGNMENTS.Status` | `Pending`, `Active`, `Declined`, `Revoked`, `Replaced`, `Completed` |
| `HANDOVER_REQUESTS.Status` | `Pending_Executor`, `Draft`, `Pending_Legal`, `Additional_Info`, `Approved`, `In_Progress`, `Completed`, `Rejected`, `Declined`, `Cancelled` |
| `HANDOVER_REQUESTS.RequestType` | `Manual`, `ExecutorReport`, `DeadManSwitch`, `AdminOpened` |
| `HANDOVER_CASES.Status` | `Pending`, `In_Progress`, `Completed`, `Received`, `Cancelled` |
| `LEGAL_VERIFICATIONS.Status` | `Pending`, `Approved`, `Rejected`, `Additional_Info` |
| `PROOF_OF_LIFE.Status` | `Active`, `Warning`, `Triggered`, `Paused` |
| `TWO_FACTOR_AUTHS.Method` | `Email`, `Totp` |

> Lưu ý: tên trạng thái của DB (theo repo tham khảo, ví dụ `Pending_Legal`) khác với blueprint (`PendingLegalReview`). Cần chốt một bộ tên — xem Q4.

## 6. Quyết định đã chốt (01/12/2026)

| # | Quyết định |
| --- | --- |
| Q1 | **Schema nằm thành file trong dự án** (model EF trong `DigitalVault.DAL`), không phụ thuộc DB trên máy. Hiện vẫn phát triển trên **SQL Server**. Khi base ổn định sẽ chuyển sang **Supabase (PostgreSQL) + Docker** để đồng đội pull về là code được. → Tránh tính năng chỉ có ở SQL Server; migration "thật" tạo cho PostgreSQL khi chuyển |
| Q2 | **Giữ khóa `int IDENTITY`** (thay R2 = GUID) |
| Q3 | **Beneficiary bắt buộc có tài khoản** (thay R3 = mời qua email). Giữ `BENEFICIARY_ASSIGNMENTS.BeneficiaryId → USERS`; không thêm bảng `BENEFICIARIES`. B7 đóng |
| Q4 | **Tên trạng thái theo DB** (`Pending_Executor`, `Pending_Legal`, `Additional_Info`, `In_Progress`…), danh sách ở §5. `handover-workflow.md` có bảng đối chiếu |
| Q5 | **Sửa các mục nền tảng trong model trước migration đầu tiên** (user chấp nhận vì cần thiết — lý do ở §6.1). Không sửa DB SQL Server hiện tại bằng tay |

### 6.1 Vì sao Q5 quan trọng

Các mục dưới đây quyết định **hình dạng entity** mà mọi service, test và API phía trên sẽ dựa vào. Sửa bây giờ (DB rỗng, chưa có code nghiệp vụ) chỉ là đổi model. Sửa sau thì mỗi mục kéo theo migration, viết lại code đã dùng nó và có thể phải chuyển dữ liệu thật.

| Nhóm | Mục | Nếu để sau |
| --- | --- | --- |
| **Nền tảng — làm trước migration đầu** | D2 concurrency token, D3 unique bất biến, D4 bỏ CASCADE trên bằng chứng, D1 CHECK status | Lỗi ghi đè/trùng/mất bằng chứng xảy ra âm thầm; dữ liệu sai đã vào DB thì phải dọn tay |
| | S1 hash refresh token, S2 bỏ CCCD, S3 mã hóa TOTP secret, S4 cột dữ liệu mã hóa của tài sản | Phải đổi kiểu cột + viết lại luồng auth/asset + mã hóa lại dữ liệu đã lưu thô |
| | B1/B13 `DocumentType`, B14 hướng dẫn bàn giao, B2 thông tin phân công Executor (method, pool size) | Luật "chỉ Executor nộp giấy chứng tử" và audit random Executor không kiểm chứng được bằng dữ liệu |
| | D5 quan hệ 1–1 (Authentication, 2FA, ProofOfLife) | Code phải xử lý trường hợp "nhiều bản ghi" vô nghĩa |
| **Làm theo sprint dùng tới** | S7 OTP, S8 Google login (Sprint 2); B8 thông báo tổng quát (Sprint 4); B5 lịch sử trạng thái, B11 file trong kênh trao đổi, B15 khóa ký, B16 KYC (Sprint 5); B6 audit mở rộng, B17 cảnh báo (Sprint 6); B3 hồ sơ Executor, B9 settings, B18 tích hợp (Sprint 7); P1 index composite (khi có query) | Không ảnh hưởng nền tảng |
| **Bỏ / không áp dụng** | B7 (Q3), P2 RCSI và P6 `sysdatetime` (đặc thù SQL Server — xử lý khi chuyển PostgreSQL), S10 (Q2) | — |

Ghi chú tương thích PostgreSQL: concurrency token dùng thuộc tính `[Timestamp]`/`IsRowVersion()` ở SQL Server và `xmin` ở PostgreSQL. Cấu hình nên đặt trong `Configurations/` để đổi một chỗ khi chuyển provider.

### 6.2 Thứ tự migration cho phần Executor/LegalVerifier (chốt 02/12/2026)

| Mục | Khi nào | Ghi chú |
| --- | --- | --- |
| B5 lịch sử trạng thái hồ sơ | **Làm đầu tiên** | BR-18 và timeline (EXE-4) cần; cũng là chỗ lưu lý do từ chối |
| B15 khóa ký của LegalVerifier | **Trước LEG-3** | Gồm khóa riêng đã mã hóa; không bao giờ trả khóa riêng ra API hoặc log |
| B11 file trong kênh trao đổi | Khi làm EXE-5 | Chỉ thêm cột `MESSAGES.HandoverDocumentId` NULL |
| B3 hồ sơ nghề nghiệp | Cùng phần Admin | Admin mới là người tạo và xác minh hồ sơ |

**Trong lúc chưa có B3:**

- Coi mọi Executor/LegalVerifier có tài khoản Active, không bị khóa là đã xác minh; giới hạn 10 phân công/người (R10) lấy từ cấu hình.
- Vẫn kiểm tra đủ các điều kiện còn lại (không phải Owner/Beneficiary của kho, chưa từng từ chối hoặc bị thu hồi với kho đó…).
- Gom kiểm tra vào `ExecutorEligibilityRules` và `LegalVerifierEligibilityRules` để sau này chỉ sửa một chỗ.
- BR-12 tạm thiếu tiêu chí "profile đã xác minh"; API danh sách Executor chưa trả `organization`.

## 7. Scaffold (đã dùng một lần) và hướng hiện tại

- 01/12/2026: scaffold `AppDbContext` + 25 entity từ DB này bằng `dotnet-ef` 10.0.15 (bảng `DIGITAL_VAULTS` → class `Vault`).
- Sau quyết định Q1, **model EF trong dự án là nguồn chuẩn (code-first)**; quy trình scaffold lại và T4 templates đã bỏ. Các sửa đổi nền tảng (Q5): [foundation-model-changes.md](foundation-model-changes.md).
- Model mới **lệch** DB SQL Server hiện tại (đổi tên bảng `REFRESH_TOKENS`, thêm/bỏ cột, bỏ default). DB đó giữ làm tham khảo; database chuẩn sẽ được tạo bằng migration khi chuyển sang PostgreSQL. Test dùng LocalDB + `EnsureCreated`.
- Không có connection string trong code; connection string dev nằm trong User Secrets của `DigitalVault.API`.
