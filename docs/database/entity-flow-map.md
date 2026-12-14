# Entity theo luồng nghiệp vụ — DigitalVault

> Nguồn entity: model code-first trong `src/DigitalVault.DAL` (khởi tạo bằng scaffold từ `DigitalVaultDB` 01/12/2026, sau đó sửa theo [foundation-model-changes.md](foundation-model-changes.md)). Namespace `DigitalVault.DAL.Entities`, enum trong `DigitalVault.DAL.Enums`, context `DigitalVault.DAL.Context.AppDbContext`.
> Ký hiệu: **W** = luồng ghi (insert/update), **R** = chỉ đọc (kiểm tra quyền, hiển thị). Đánh giá chất lượng schema: [database-review.md](database-review.md).
> Mã yêu cầu (OWN-1, EXE-5…) theo đặc tả [`docs/requirements/project-requirements.md`](../requirements/project-requirements.md).
> Khi thêm luồng hoặc đổi schema, cập nhật file này. Dòng ghi *(thiếu)* là dữ liệu chưa có trong DB — xem mã tương ứng trong database-review.

## 1. Bảng tra entity ↔ bảng

| Entity (CLR) | DbSet | Bảng | Ghi chú |
| --- | --- | --- | --- |
| `User` | `Users` | `USERS` | Hồ sơ người dùng; `Roles` là quan hệ nhiều-nhiều qua `USER_ROLES` |
| `Role` | `Roles` | `ROLES` | 5 role seed: Admin, Owner, Executor, Beneficiary, LegalVerifier |
| *(bảng nối)* | — | `USER_ROLES` | Map tự động thành `User.Roles` / `Role.Users` |
| `Authentication` | `Authentications` | `AUTHENTICATIONS` | Mật khẩu hash, đếm sai, khóa tạm |
| `TwoFactorAuth` | `TwoFactorAuths` | `TWO_FACTOR_AUTHS` | 2FA Email/TOTP (`SecretEncrypted` AES-GCM, `LastUsedTimeStep` chống replay, `FailedCount`/`LockedUntil` khóa đoán mã; unique một hàng `IsEnabled` mỗi user) |
| `TwoFactorRecoveryCode` | `TwoFactorRecoveryCodes` | `TWO_FACTOR_RECOVERY_CODES` | Mã khôi phục 2FA dùng một lần (chỉ HMAC), unique `(UserId, CodeHash)` |
| `LoginChallenge` | `LoginChallenges` | `LOGIN_CHALLENGES` | Bước 2 đăng nhập 2FA: chỉ lưu SHA-256 của challenge id, hạn 5 phút, đếm lần thử, `SecurityStamp` lúc phát |
| `ExternalLogin` | `ExternalLogins` | `EXTERNAL_LOGINS` | Liên kết Google `(Provider, ProviderSubject)`, unique cả theo `(UserId, Provider)` |
| `RefreshToken` | `RefreshTokens` | `REFRESH_TOKENS` | Phiên đăng nhập (lưu `TokenHash`, `FamilyId` = session id, `CreatedByIp`, `UserAgent`, `SecurityStamp` nullable, thu hồi theo family; mỗi request kiểm tra family còn token sống) |
| `OtpChallenge` | `OtpChallenges` | `OTP_CHALLENGES` | Mã OTP một lần (chỉ HMAC của mã; Purpose: EmailVerification, LoginTwoFactor, PasswordReset, BeneficiaryStepUp, AssetSecretStepUp) |
| `Vault` ⚠️ | `DigitalVaults` | `DIGITAL_VAULTS` | Đổi tên từ `DigitalVault` (trùng namespace); file là `Entities/DigitalVault.cs` |
| `DigitalAsset` | `DigitalAssets` | `DIGITAL_ASSETS` | Tài sản số trong kho |
| `AssetDocument` | `AssetDocuments` | `ASSET_DOCUMENTS` | File đính kèm tài sản (Owner upload) |
| `EncryptionKey` | `EncryptionKeys` | `ENCRYPTION_KEYS` | Khóa mã hóa (đã wrap) **theo tài sản**, unique `(AssetId, KeyVersion)` |
| `BeneficiaryAssignment` | `BeneficiaryAssignments` | `BENEFICIARY_ASSIGNMENTS` | Phân bổ % tài sản cho người thụ hưởng |
| `ExecutorAssignment` | `ExecutorAssignments` | `EXECUTOR_ASSIGNMENTS` | Phân công Executor cho kho |
| `ProofOfLife` | `ProofOfLives` | `PROOF_OF_LIFE` | Lịch xác nhận còn sống (dead-man switch); tạo tự động khi Owner tạo vault đầu tiên (hoặc do job bù) |
| `Invitation` | `Invitations` | `INVITATIONS` | Lời mời qua email (hiện chỉ `Executor`): `Email` đã chuẩn hóa, `TokenHash` (SHA-256, unique), `Status` Pending/Accepted/Declined/Revoked/Expired + CHECK; unique có filter `(VaultId, InvitationType)` khi `Pending`; index `Email`. Migration `AddInvitations` |
| `HandoverRequest` | `HandoverRequests` | `HANDOVER_REQUESTS` | Hồ sơ bàn giao cấp kho, gắn Executor |
| `HandoverCase` | `HandoverCases` | `HANDOVER_CASES` | Hồ sơ con theo từng phân bổ → **quyền truy cập của Beneficiary** |
| `HandoverDocument` | `HandoverDocuments` | `HANDOVER_DOCUMENTS` | Giấy chứng tử + bằng chứng do Executor nộp |
| `LegalVerification` | `LegalVerifications` | `LEGAL_VERIFICATIONS` | Mỗi vòng thẩm định của LegalVerifier |
| `DigitalSignature` | `DigitalSignatures` | `DIGITAL_SIGNATURES` | Chữ ký số của người thẩm định |
| `BeneficiaryReceipt` | `BeneficiaryReceipts` | `BENEFICIARY_RECEIPTS` | Beneficiary xác nhận đã nhận |
| `Notification` | `Notifications` | `NOTIFICATIONS` | Thông báo in-app |
| `AuditLog` | `AuditLogs` | `AUDIT_LOGS` | Nhật ký kiểm toán (append-only) |
| `SubscriptionPlan` | `SubscriptionPlans` | `SUBSCRIPTION_PLANS` | Gói dịch vụ — *phase sau* |
| `UserSubscription` | `UserSubscriptions` | `USER_SUBSCRIPTIONS` | Gói của user — *phase sau* |
| `PaymentTransaction` | `PaymentTransactions` | `PAYMENT_TRANSACTIONS` | Giao dịch thanh toán — *phase sau* |
| `Conversation` | `Conversations` | `CONVERSATIONS` | Kênh trao đổi theo hồ sơ Executor ↔ LegalVerifier (EXE-5) |
| `Message` | `Messages` | `MESSAGES` | Tin nhắn trong kênh trao đổi (REST; realtime làm sau) |

## 2. Entity theo từng luồng

### Luồng 1 — Đăng ký, đăng nhập, 2FA, Google, refresh token (Sprint 2)
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `User` | W | Tạo tài khoản (luôn role Owner), cập nhật trạng thái |
| `Role`, `User.Roles` | R/W | Gán role Owner khi đăng ký; đọc role đưa vào JWT |
| `Authentication` | W | Lưu hash mật khẩu, `FailedLoginCount`, `LockedUntil`, `LastLoginAt` |
| `TwoFactorAuth` | R/W | Bật/tắt 2FA, kiểm tra khi đăng nhập |
| `RefreshToken` | W | Cấp, xoay vòng, thu hồi phiên |
| `AuditLog` | W | Đăng nhập thành công/thất bại, khóa tài khoản |
| `OtpChallenge` | R/W | OTP xác minh email, quên/đặt mật khẩu, email 2FA (setup/disable/đăng nhập), đặt mật khẩu lần đầu (**đã có** — review S7). Chỉ lưu HMAC của mã |
| `LoginChallenge` | R/W | Đăng nhập 2 bước (mật khẩu hoặc Google → 202 → `2fa/verify`) |
| `TwoFactorRecoveryCode` | R/W | Phát 10 mã khi bật 2FA; tiêu thụ khi dùng thay mã 2FA |
| `ExternalLogin` | R/W | Đăng nhập Google: khớp `(Google, sub)`, tạo liên kết lần đầu (review S8, **đã có**) |
| `User.SecurityStamp` | R | Đưa vào JWT (`sstamp`), so khớp mỗi request (review S9, **đã có**) |

### Luồng 2 — Hồ sơ cá nhân & bảo mật tài khoản (Sprint 2)
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `User` | R/W | Xem/sửa họ tên, điện thoại (**đã có**) |
| `Authentication` | W | Đổi/đặt mật khẩu (**đã có**) |
| `TwoFactorAuth`, `TwoFactorRecoveryCode` | W | Bật/tắt 2FA, mã khôi phục, bộ đếm/khóa đoán mã (**đã có**) |
| `RefreshToken` | R/W | Xem/thu hồi phiên đăng nhập (**đã có**) |
| `AuditLog` | R/W | Lịch sử hoạt động của chính mình |

### Luồng 3 — Owner quản lý kho & tài sản (Sprint 3) · OWN-1, OWN-4, OWN-5

**Đợt 4 (03/12/2026):** `AUDIT_LOGS` đọc cho `/me/activity` (theo `UserId`) và access-log vault (không có VaultId: lọc theo `EntityType` `Vault`/`Asset`/`AssetDocument`/`BeneficiaryAssignment` + EXISTS trên id cùng loại); `EXECUTOR_ASSIGNMENTS`, `HANDOVER_REQUESTS` chỉ đọc (xem executor của vault, danh sách case của Owner, chặn confirm proof-of-life khi có hồ sơ mở).

**Đã implement 03/12/2026 (đợt 1 + 2):** vault CRUD (tạo ra là `Active`, xóa mềm = `Closed` + asset/phân bổ Active → `Revoked`), asset CRUD, xem secret. Đợt 2: tài liệu đính kèm asset (upload/list/tải/thu hồi, blob mã hóa trong `STORED_FILES`) và hướng dẫn bàn giao của vault/asset. `GET access-log` đã làm (đợt 4). Sửa/xóa chỉ khi vault `Active` (hoặc `Draft` cũ) và không có `HandoverRequest` mở (`StatusSets.OpenHandoverRequest`).
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `Vault` | W | Tạo (Active)/sửa/đóng kho (scope theo `OwnerId`); `ConcurrencyStamp` = `version` |
| `ProofOfLife` | W | Tạo vault ⇒ tạo dòng của Owner nếu chưa có (cùng transaction; mặc định theo runtime policy, `LastPingAt = now`) |
| `Invitation` | W | Đóng vault ⇒ lời mời Executor `Pending` → `Revoked` |
| `DigitalAsset` | W | Tạo/sửa/thu hồi tài sản |
| `AssetDocument` | W | Upload/tải/thu hồi file (mã hóa). Metadata only; `StoragePath` = khóa ngẫu nhiên trỏ `StoredFile`, không lộ ra API; tối đa 20 Active/asset; xóa vault/asset ⇒ Active → `Revoked` |
| `StoredFile` | R/W | **Bảng mới `STORED_FILES`** (`StorageKey` PK, `Content` bytea đã mã hóa, `CreatedAt`; không FK, insert-only) qua `IFileStorage`; ghi cùng transaction với metadata; list không bao giờ đọc `Content`. Dùng lại được cho giấy chứng tử (Executor) |
| `EncryptionKey` | R/W | DEK ngẫu nhiên theo tài sản, wrap bằng KEK (`Algorithm = AES-256-GCM`, `KeyVersion = 1`, `Status = Active`); secret nằm ở `DigitalAsset.EncryptedPayload` (AAD gắn asset id). Tạo asset: lưu 2 lần trong một transaction (cần `AssetId`). `AssetKeyProvider` là chỗ duy nhất get-or-create DEK (secret, document, instructions đều dùng; AAD khác nhau: `...`, `...|doc:{storageKey}`, `...|instructions`); tạo DEK đồng thời → vi phạm unique `(AssetId, KeyVersion)` → 409 |
| `Vault`/`DigitalAsset` `.HandoverInstructionsEncrypted` | W | Hướng dẫn bàn giao (mã hóa); vault: `IEncryptionService` purpose `vault-instructions:{vaultId}`; asset: DEK. Chỉ đọc ở detail, không có trong list |
| `HandoverRequest` | R | Chặn sửa/xóa khi vault có hồ sơ bàn giao mở |
| `BeneficiaryAssignment` | W | Xóa asset/vault ⇒ allocation Active → `Revoked` |
| `AuditLog` | W | Mọi thao tác thay đổi và mỗi lần xem secret (`Asset.SecretViewed`, **không cần step-up OTP**), cùng transaction; cột `EntityType` = `Vault`/`Asset` |
| `AuditLog` | R | **OWN-5** lịch sử truy cập vào kho của mình (ai xem/tải gì) |
| *(thiếu)* | — | `ASSET_DOCUMENTS.DocumentType` cho di chúc/giấy tờ sở hữu (B13); ~~hướng dẫn bàn giao (B14), cột dữ liệu mã hóa (S4)~~ đã thêm vào model |
| `UserSubscription`, `SubscriptionPlan` | R | *(phase sau)* giới hạn số kho/dung lượng |

### Luồng 4 — Owner phân bổ tài sản cho người thụ hưởng (Sprint 4) · OWN-2

**Đã implement 03/12/2026 (đợt 1):** `POST /vaults/{v}/assets/{a}/allocations` và `beneficiaries` trong `POST .../assets`. **Đợt 3 (03/12/2026):** liệt kê (2 query: asset Active + allocation Active, gom trong bộ nhớ), sửa %, thu hồi (`Revoked`) và phân bổ cả kho. Mọi thay đổi allocation đều `Touch` asset; phân bổ cả kho `Touch` mọi asset và cả vault (xung đột với tạo asset song song). Audit `Allocation.Updated/Revoked` (entity `BeneficiaryAssignment`), `Allocation.Created` (mỗi asset). Chưa làm: `Notification`, gom theo beneficiary (`/beneficiaries`). Chống vượt 100% khi song song: mỗi lần thêm phân bổ đổi `ConcurrencyStamp` của asset (request thứ hai ⇒ 409).

"Nhóm tài sản" = kho (G2): chỉ định cho cả kho = tạo `BeneficiaryAssignment` cho mọi tài sản Active trong kho.
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `BeneficiaryAssignment` | W | Tạo/sửa % phân bổ, thu hồi (tổng ≤ 100%/tài sản) |
| `User` | R | Tìm người thụ hưởng theo email (phải có tài khoản `Active`, tức đã xác minh email — xem review B7); không phải chính Owner |
| `ExecutorAssignment` | R | Từ chối người đang là Executor `Pending`/`Active` của kho (xung đột lợi ích; chỉ đọc) |
| `User.Roles` | W | Gán thêm role Beneficiary |
| `DigitalAsset`, `Vault` | R | Kiểm tra tài sản thuộc kho của Owner |
| `Notification`, `AuditLog` | W | Báo người thụ hưởng, ghi nhật ký |

### Luồng 5 — Phân công Executor (Owner chỉ định / hệ thống random) (Sprint 4) · OWN-6
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `ExecutorAssignment` | W | Lưu phân công (Pending → Active / Declined / Revoked) |
| `User`, `User.Roles`, `Authentication` | R | Lọc Executor đủ điều kiện: role Executor, Active, không bị khóa, không phải Owner |
| `BeneficiaryAssignment` | R | Loại người đang là Beneficiary của kho (xung đột lợi ích) |
| `Vault` | R | Kiểm tra quyền Owner, trạng thái kho |
| `Notification`, `AuditLog` | W | Báo Executor/Owner; audit cách chọn (chỉ định/random) |
| `ProfessionalProfile` | R | Random / danh sách / nominate theo userId / admin reassign chỉ định user chỉ chọn **chuyên gia Executor đã xác minh** (`ProfessionType = Executor`, `VerifiedAt` not null); kiểm tra lại người đang giữ assignment **không** cần profile |
| `Invitation` | W | Owner mời Executor qua email (thay lời mời `Pending` cũ: `Revoked`, flush trước khi insert vì unique index); chấp nhận/từ chối/hết hạn/thu hồi (nominate chuyên gia, xóa vault, proof-of-life mở case) |
| `ExecutorAssignment` | W | Chấp nhận lời mời ⇒ tạo `Active` ngay (`OwnerNominated`); revoke/decline/quá hạn ngoài case **không** random, chỉ thông báo Owner |
| `User.Roles` | W | Chấp nhận lời mời thêm role `Executor` nếu thiếu |

### Luồng 6 — Xác nhận còn sống & dead-man switch (Sprint 6) · OWN-3, EXE-1
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `ProofOfLife` | W | Owner bấm "Tôi còn sống" / đổi cài đặt; **tạo vault** tạo dòng nếu chưa có, hoặc khởi động lại dòng cũ khi Owner không còn vault Active/UnderHandover/Released; job đổi Warning/Triggered và (bước cuối) bù dòng cho Owner có vault Active mà chưa có dòng |
| `Vault` | R | Lấy các kho Active của Owner khi quá hạn; tìm Owner có vault Active chưa có dòng proof-of-life |
| `HandoverRequest` | W | Job mở hồ sơ (`RequestType = DeadManSwitch`) |
| `Invitation` | W | Mở hồ sơ thu hồi lời mời Executor `Pending` của vault (audit `Invitation.Revoked`, actor null) |
| `Notification`, `AuditLog` | W | Nhắc Owner, báo mở hồ sơ |

### Luồng 7 — Executor xử lý hồ sơ bàn giao (Sprint 5) · EXE-2, EXE-3, EXE-4
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `HandoverRequest` | W | Mở hồ sơ (báo tử), nhận/từ chối, nộp thẩm định, hoàn tất |
| `HandoverCase` | W | Tạo một case cho mỗi phân bổ Active của kho |
| `HandoverDocument` | W | **Chỉ Executor được giao** nộp giấy chứng tử & bằng chứng (`UploadedBy` = Executor) |
| `ExecutorAssignment` | R | Kiểm tra Executor là người được giao, assignment Active |
| `BeneficiaryAssignment`, `DigitalAsset`, `Vault` | R | Danh sách tài sản/người nhận trong hồ sơ (không xem nội dung bí mật) + **hướng dẫn bàn giao** của Owner (EXE-2, cột `HandoverInstructionsEncrypted`) |
| `HandoverCase`, `BeneficiaryReceipt` | R | **EXE-4** tiến độ bàn giao từng tài sản cho từng người thụ hưởng |
| `Notification`, `AuditLog` | W | Báo Owner/LegalVerifier; audit upload giấy chứng tử |

### Luồng 8 — LegalVerifier thẩm định (Sprint 5) · LEG-1 → LEG-4
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `LegalVerification` | W | Tạo vòng thẩm định khi nộp; Approve / Reject / Additional_Info |
| `DigitalSignature` | W | **LEG-3** ký xác nhận điện tử khi Approve (khóa của verifier — *thiếu* `SIGNING_KEYS`, B15) |
| *(adapter)* `ISignatureService` | — | **LEG-2** xác thực chữ ký số của tài liệu được tải lên (mock, G4) |
| `HandoverRequest` | W | Chuyển trạng thái hồ sơ theo quyết định |
| `HandoverDocument`, `AssetDocument` | R | Xem/tải bằng chứng và tài liệu tài sản trong phạm vi hồ sơ |
| `User`, `User.Roles` | R | Chọn verifier đủ điều kiện, không xung đột lợi ích |
| `ProofOfLife` | R | Hiển thị lần xác nhận còn sống gần nhất của Owner |
| `Notification`, `AuditLog` | W | Báo Executor/Owner; audit quyết định |

### Luồng 9 — Beneficiary nhận tài sản (Sprint 5) · BEN-1 → BEN-4
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `HandoverCase` | R/W | **Nguồn quyền**: chỉ thấy case của chính mình sau khi hồ sơ được duyệt; chuyển `Received` |
| `BeneficiaryAssignment` | R | Xác định tài sản và % được nhận |
| `DigitalAsset`, `AssetDocument`, `EncryptionKey` | R | Giải mã và xem/tải đúng tài sản được cấp |
| `BeneficiaryReceipt` | W | Xác nhận đã nhận kèm ghi chú |
| *(thiếu)* `KYC_VERIFICATIONS` + `IKycProvider` (mock) | W | **BEN-2** xác thực danh tính (KYC) trước lần xem đầu, cộng OTP step-up (B16) |
| `HandoverRequest` | R | Kiểm tra trạng thái đã Approved/Completed |
| `AuditLog` | W | Mỗi lần xem/tải, xác nhận nhận |
| `OtpChallenge` (`BeneficiaryStepUp`), `AuditLog` | R/W | **Step-up (đã implement 04/12/2026):** `request` phát OTP email; `verify` thành công ghi audit `Beneficiary.StepUpVerified` — dòng audit này là "phiên step-up" (hiệu lực `Otp:StepUpValidMinutes`, mặc định 15 phút, tính từ `Timestamp`), không thêm bảng/cột |

**Đã implement 04/12/2026:** `designations` (đọc `BENEFICIARY_ASSIGNMENTS` Active → vault + owner, không asset), `inheritances` list/detail/documents/content (grant = `HANDOVER_CASES` In_Progress/Received của chính mình; detail set `FirstAccessedAt` lần đầu, audit `Beneficiary.AssetViewed` entity `Asset`, tải file audit `Beneficiary.DocumentDownloaded` entity `AssetDocument` — nên Owner thấy trong access-log vault). Notification: chỉ thêm phần đọc/đánh dấu đã đọc (không thêm cột `ReadAt`). Owner: `dashboard`/`readiness` chỉ đọc (vault, asset, allocation, executor assignment, handover request); `GET/DELETE /vaults/{v}/beneficiaries` suy ra từ `BENEFICIARY_ASSIGNMENTS` (DELETE = Revoked mọi allocation Active của người đó, audit `Allocation.Revoked` + `Beneficiary.Removed`).

### Luồng 10 — Thông báo (mọi sprint)
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `Notification` | R/W | Danh sách, đếm chưa đọc, đánh dấu đã đọc (chỉ của chính mình) |
| `HandoverCase` | R | Liên kết thông báo với hồ sơ (FK `HandoverId`) |

### Luồng 11 — Admin (Sprint 7) · ADM-1 → ADM-4
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `User`, `Role`, `User.Roles` | W | Tạo tài khoản Executor/LegalVerifier, đổi role, khóa/mở khóa |
| `Authentication`, `RefreshToken` | W | Khóa đăng nhập, thu hồi phiên khi khóa tài khoản |
| `ExecutorAssignment`, `HandoverRequest`, `LegalVerification` | R/W | Xem toàn bộ hồ sơ, phân công lại, hủy có lý do |
| `AuditLog` | R/W | Tra cứu nhật ký; mọi hành động Admin đều được ghi |
| *(thiếu)* `SECURITY_ALERTS` | R/W | **ADM-2** xem/xử lý cảnh báo truy cập bất thường (B17) |
| *(thiếu)* `SYSTEM_SETTINGS` | W | **ADM-3** chính sách mã hóa, sao lưu, mặc định Dead Man's Switch (B9) |
| *(thiếu)* `INTEGRATION_SETTINGS` | W | **ADM-4** eKYC, chữ ký số, công chứng điện tử (mock, B18) |
| `Role` | R | **ADM-1** ma trận quyền theo role (chỉ đọc, role cố định — G5) |
| `SubscriptionPlan`, `PaymentTransaction` | R/W | *(phase sau)* quản lý gói và thanh toán |

### Luồng 12 — Audit (xuyên suốt)
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `AuditLog` | W (append-only) | Ghi trong **cùng transaction** với thay đổi nghiệp vụ (qua `ITransactionManager`) |

### Luồng 13 — Gói dịch vụ & thanh toán VNPay (đã làm 08/12/2026)
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `SubscriptionPlan` | R | Danh sách gói đang bán, giá/thời hạn khi mua, hạn mức (`MaxVaults`, `MaxStorageBytes`) khi tạo vault/upload; seed Free (id 1) + Premium (id 2) |
| `UserSubscription` | R/W | Gói hiện tại = Active mới nhất có `EndDate > now` (đọc, không job); IPN/return thành công tạo mới hoặc cộng `EndDate` (có `ConcurrencyStamp`) |
| `PaymentTransaction` | R/W | Tạo Pending (`TransactionCode` = `vnp_TxnRef`), chốt Success/Failed đúng một lần bởi IPN hoặc return (idempotent, `ConcurrencyStamp`); lịch sử `GET /payments` |
| `User` | R | Chủ giao dịch/gói (actor từ JWT) |
| `DigitalVault` | R | Đếm vault chưa Closed của Owner để áp hạn mức |
| `AssetDocument` | R | Tổng `SizeBytes` do Owner tải lên (kể cả Revoked) để áp hạn mức dung lượng |
| `AuditLog` | W | `Payment.Created/Succeeded/Failed` cùng transaction |

### Luồng 14 — Trao đổi Executor ↔ LegalVerifier theo hồ sơ (Sprint 5) · EXE-5
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `Conversation` | W | Mỗi hồ sơ một kênh (`RequestId`), tạo khi hồ sơ được gửi thẩm định |
| `Message` | W | Gửi/đọc tin nhắn qua REST (realtime làm sau) |
| `HandoverRequest`, `LegalVerification` | R | **Quyền**: chỉ Executor được giao và LegalVerifier được giao của hồ sơ |
| `HandoverDocument` | W | Tài liệu xác minh trao đổi trong kênh (*thiếu* liên kết tin nhắn ↔ file, B11) |
| `Notification`, `AuditLog` | W | Báo có tin nhắn mới; audit gửi tài liệu |

### Luồng 15 — Giám sát bảo mật (Sprint 6–7) · ADM-2
| Entity | R/W | Dùng để |
| --- | --- | --- |
| `AuditLog` | R | Job quét theo luật (đăng nhập sai nhiều, tải hàng loạt, bị từ chối lặp lại) |
| *(thiếu)* `SECURITY_ALERTS` | W | Lưu cảnh báo (B17) |
| `Notification` | W | Báo Admin |

## 3. Ma trận entity × luồng

| Entity | 1 Auth | 2 Profile | 3 Kho/TS | 4 Phân bổ | 5 Executor | 6 Còn sống | 7 Executor xử lý | 8 Thẩm định | 9 Nhận TS | 10 Thông báo | 11 Admin | 13 Gói | 14 Trao đổi |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| User | W | W | | R | R | | | R | | | W | R | R |
| Role / USER_ROLES | W | | | W | R | | | R | | | W | | |
| Authentication | W | W | | | R | | | | | | W | | |
| TwoFactorAuth | W | W | | | | | | | | | | | |
| RefreshToken | W | W | | | | | | | | | W | | |
| Vault | | | W | R | R | R | R | | | | R | | |
| DigitalAsset | | | W | R | | | R | R | R | | | | |
| AssetDocument | | | W | | | | | R | R | | | | |
| EncryptionKey | | | W | | | | | | R | | | | |
| BeneficiaryAssignment | | | W | W | R | | R | | R | | | | |
| ExecutorAssignment | | | | R | W | | R | | | | W | | |
| ProofOfLife | | | | | | W | | R | | | | | |
| HandoverRequest | | | R | | | W | W | W | R | | W | | R |
| HandoverCase | | | | | | | W | | W | R | | | |
| HandoverDocument | | | | | | | W | R | | | | | |
| LegalVerification | | | | | | | | W | | | W | | |
| DigitalSignature | | | | | | | | W | | | | | |
| BeneficiaryReceipt | | | | | | | | | W | | | | |
| Notification | | | | W | W | W | W | W | | W | | | |
| AuditLog | W | R | W | W | W | W | W | W | W | | R | | |
| SubscriptionPlan / UserSubscription / PaymentTransaction | | | R | | | | | | | | W | W | |
| Conversation / Message | | | | | | | W | W | | | | | W |
