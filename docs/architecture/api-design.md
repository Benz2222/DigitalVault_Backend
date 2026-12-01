# API Design — DigitalVault (Blueprint)

> Trạng thái: **Approved — user chốt 01/12/2026** (Sprint 0). Chưa implement controller/API.

## 0. Vị trí trong kiến trúc 3-Layer

| Phần của API | Layer / thư mục |
| --- | --- |
| Controller theo module (route, `[Authorize]` policy, gọi service) | `DigitalVault.API/Controllers` |
| Model thuần HTTP: multipart form (`IFormFile`), paging/filter query | `DigitalVault.API/Models` |
| API validation (hình thức request) | `DigitalVault.API/Validators` |
| Request/Response DTO (body JSON, response) | `DigitalVault.BLL/DTOs/<Module>` (API dùng lại) |
| Service xử lý use case, kiểm tra quyền trên resource, business rules | `DigitalVault.BLL/Services` (interface ở `BLL/Interfaces`) |
| Truy vấn/ghi dữ liệu | `DigitalVault.DAL/Repositories` + `IUnitOfWork` |

Mỗi module dưới đây ghi "Phụ thuộc" là các **service BLL** và **repository/bảng DAL** mà module đó dùng. Controller không bao giờ gọi trực tiếp repository.

## 1. Quy ước chung

| Chủ đề | Quy ước |
| --- | --- |
| Base path | `/api/v1` |
| Format | JSON (camelCase); upload dùng `multipart/form-data`; download trả stream với `Content-Disposition: attachment` |
| Auth | `Authorization: Bearer <accessToken>` cho mọi endpoint trừ nhóm public của Auth |
| Actor | Luôn lấy từ JWT (`sub`). Body/query **không** có `ownerId`, `uploadedBy`, `executorId` để xác định người thực hiện |
| ID | GUID trong route |
| Phân trang | Query `page` (≥1, mặc định 1), `pageSize` (1–100, mặc định 20). Response `{ items, page, pageSize, totalCount }` |
| Lọc/sắp xếp | Query whitelist theo endpoint (ví dụ `status`, `search`, `sort=createdAt_desc`) |
| Lỗi | ProblemDetails `{ type, title, status, code, traceId, errors? }` |
| Concurrency | Resource có `ConcurrencyStamp` trả về dạng chuỗi Guid `version`; PUT/PATCH gửi lại `version` ⇒ lệch trả 409 |
| Idempotency | POST chuyển trạng thái chỉ hợp lệ từ trạng thái nguồn ⇒ gọi lặp trả 409 `INVALID_STATE` |

### Mã trạng thái

| Code | Khi nào |
| --- | --- |
| 200 / 201 / 204 | Thành công (201 kèm `Location` khi tạo mới) |
| 202 | Login cần bước 2FA |
| 400 | Input không hợp lệ |
| 401 | Thiếu/sai/hết hạn token; tài khoản bị khóa/vô hiệu |
| 403 | Đúng là người dùng hợp lệ nhưng **sai role** hoặc **thiếu step-up OTP** |
| 404 | Resource không tồn tại **hoặc không thuộc quyền** (chống IDOR, không phân biệt 2 trường hợp) |
| 409 | Sai trạng thái workflow, trùng dữ liệu, xung đột concurrency |
| 413 | File quá lớn |
| 415 | Loại file không cho phép |
| 422 | Vi phạm business rule (tổng phân bổ > 100%, không có Executor đủ điều kiện…) |
| 429 | Vượt rate limit |

### Ký hiệu quyền

`Public` · `Auth` (mọi user đăng nhập) · `Owner(own)` = role Owner **và** sở hữu resource · `Executor(assigned)` = role Executor **và** assignment hiệu lực với vault/case · `LegalVerifier(assigned)` = được phân công case · `Beneficiary(grant)` = có `BeneficiaryAccessGrant` của chính mình · `Admin`.

---

## 2. Authentication — `/api/v1/auth`

**Trách nhiệm:** đăng ký, xác minh email, đăng nhập (password / Google), 2FA, cấp & xoay token, quên mật khẩu.
**Phụ thuộc:** Users, OtpChallenges, RefreshTokens, ExternalLogins, UserTwoFactors, IEmailSender, IGoogleTokenValidator, AuditLog. Rate limit `auth`/`otp`.

| Method | Path | Quyền | Request → Response |
| --- | --- | --- | --- |
| POST | `/register` | Public | `{ fullName, email, password }` → 201 `{ userId, status: PendingVerification }` + gửi OTP email |
| POST | `/verify-email` | Public | `{ email, code }` → 204 |
| POST | `/resend-verification` | Public | `{ email }` → 204 (luôn 204, không tiết lộ email có tồn tại) |
| POST | `/login` | Public | `{ email, password }` → 200 `TokenResponse` hoặc 202 `{ challengeId, method }` |
| POST | `/2fa/verify` | Public | `{ challengeId, code }` → 200 `TokenResponse` |
| POST | `/2fa/resend` | Public | `{ challengeId }` → 204 (chỉ Email OTP) |
| POST | `/google` | Public | `{ idToken }` → 200 `TokenResponse` / 202 challenge |
| POST | `/refresh` | Public | `{ refreshToken }` → 200 `TokenResponse` (token mới, token cũ bị xoay) |
| POST | `/logout` | Auth | `{ refreshToken }` → 204 (revoke family) |
| POST | `/password/forgot` | Public | `{ email }` → 204 (luôn 204) |
| POST | `/password/reset` | Public | `{ email, code, newPassword }` → 204 (revoke mọi refresh token, đổi SecurityStamp) |

`TokenResponse`: `{ accessToken, accessTokenExpiresAt, refreshToken, refreshTokenExpiresAt, user: { id, fullName, email, roles[] } }`.

**Business rules**
- Đăng ký luôn gán role **Owner**; không nhận role từ client. Chưa xác minh email ⇒ không login được.
- Thông báo lỗi login chung chung (`Invalid credentials`), không phân biệt sai email/sai mật khẩu.
- 5 lần sai ⇒ khóa 15 phút. Mọi login thành công/thất bại ghi AuditLog.
- Google: email chưa có ⇒ tạo user Owner với `EmailConfirmed = true` (Google đã verify); email đã có ⇒ liên kết `ExternalLogin` nếu `email_verified`. Tài khoản bật 2FA vẫn phải qua 2FA.
- Refresh token dùng lại sau khi đã xoay ⇒ revoke toàn bộ family + audit `Auth.RefreshTokenReuseDetected`.

---

## 3. User / Profile — `/api/v1/me`

**Trách nhiệm:** hồ sơ cá nhân, mật khẩu, 2FA, phiên đăng nhập, hoạt động của chính mình.
**Phụ thuộc:** Users, UserTwoFactors, RefreshTokens, AuditLogs.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/me` | Auth | Profile + roles |
| PUT | `/me` | Auth | `{ fullName, phone }` |
| PUT | `/me/password` | Auth | `{ currentPassword, newPassword }` → revoke các phiên khác |
| POST | `/me/password` | Auth | Đặt mật khẩu lần đầu cho tài khoản chỉ Google (cần OTP email) |
| GET | `/me/2fa` | Auth | Trạng thái 2FA |
| POST | `/me/2fa/totp/setup` | Auth | → `{ otpauthUri, manualKey }` (secret tạm, chưa bật) |
| POST | `/me/2fa/totp/enable` | Auth | `{ code }` → `{ recoveryCodes[] }` (hiện 1 lần) |
| POST | `/me/2fa/email/enable` | Auth | `{ code }` |
| POST | `/me/2fa/disable` | Auth | `{ password, code }` |
| GET | `/me/sessions` | Auth | Danh sách refresh token còn hiệu lực (thiết bị, IP, thời gian) |
| DELETE | `/me/sessions/{sessionId}` | Auth (own) | Revoke một phiên |
| GET | `/me/activity` | Auth | AuditLog của chính mình (phân trang) |

**Rules:** đổi mật khẩu/2FA ⇒ đổi `SecurityStamp`; không trả TOTP secret sau khi đã bật; không trả hash/token.

---

## 4. Owner — `/api/v1/owner`

**Trách nhiệm:** dashboard của Owner, proof-of-life, danh sách Executor đủ điều kiện, theo dõi & dừng hồ sơ bàn giao liên quan tới mình.
**Phụ thuộc:** Vaults, ExecutorAssignments, ProofOfLifeSettings, HandoverCases, ExecutorEligibility.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/owner/dashboard` | Owner | Số vault/asset, tình trạng phân bổ, executor, proof-of-life |
| GET | `/owner/proof-of-life` | Owner | `{ intervalDays, graceDays, lastConfirmedAt, nextDueAt, status }` |
| POST | `/owner/proof-of-life/confirm` | Owner | Xác nhận còn sống (không body) → cập nhật `NextDueAt` |
| PUT | `/owner/proof-of-life/settings` | Owner | `{ intervalDays, graceDays }` trong giới hạn |
| GET | `/owner/executors/eligible` | Owner | `?vaultId=&search=&page=` → `[{ userId, fullName, organization }]` (không email/phone) |
| GET | `/owner/handover-cases` | Owner | Các case trên vault của mình (trạng thái, thời gian, không tài liệu) |
| POST | `/owner/handover-cases/{caseId}/halt` | Owner(own) | "Tôi vẫn còn sống" — cần step-up OTP; chỉ khi case **trước Approved** ⇒ Cancelled |
| GET | `/owner/vaults/{vaultId}/access-log` | Owner(own) | **OWN-5** ai đã xem/tải gì trong kho (Executor, LegalVerifier, Beneficiary, Admin), phân trang, lọc thời gian |
| PUT | `/vaults/{vaultId}/handover-instructions` | Owner(own) | **EXE-2** hướng dẫn bàn giao cho cả kho (mã hóa) |
| PUT | `/vaults/{vaultId}/assets/{assetId}/handover-instructions` | Owner(own) | **EXE-2** hướng dẫn cho từng tài sản |
| POST | `/vaults/{vaultId}/beneficiary-allocations` | Owner(own) | **OWN-2** chỉ định người thụ hưởng cho cả kho (nhóm tài sản): tạo phân bổ cho mọi tài sản Active |

**Rules:** `halt` là cơ chế chống khai tử sai/gian lận; sau `Approved` chỉ Admin xử lý. Owner **không** có endpoint upload giấy chứng tử.

---

## 5. Vault — `/api/v1/vaults`

**Trách nhiệm:** CRUD vault, kích hoạt, chỉ định/thu hồi Executor.
**Phụ thuộc:** Vaults, VaultKeys, DigitalAssets, AssetAllocations, ExecutorAssignments, ExecutorSelectionService, Notifications, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/vaults` | Owner | Vault của mình (phân trang, lọc status) |
| POST | `/vaults` | Owner | `{ name, description }` → 201 (Status Draft, sinh DEK) |
| GET | `/vaults/{vaultId}` | Owner(own) | Chi tiết + tóm tắt readiness |
| PUT | `/vaults/{vaultId}` | Owner(own) | `{ name, description, version }` |
| DELETE | `/vaults/{vaultId}` | Owner(own) | Soft delete — chỉ khi Draft/Active và không có case mở |
| GET | `/vaults/{vaultId}/readiness` | Owner(own) | Checklist: có asset, mỗi asset phân bổ đủ 100%, beneficiary đã liên kết/được mời, có executor |
| POST | `/vaults/{vaultId}/activate` | Owner(own) | Draft → Active; **nếu chưa có Executor ⇒ random** |
| GET | `/vaults/{vaultId}/executor` | Owner(own) | Assignment hiện tại + lịch sử |
| PUT | `/vaults/{vaultId}/executor` | Owner(own) | `{ executorUserId }` — nominate (Method OwnerNominated, Status PendingAcceptance) |
| DELETE | `/vaults/{vaultId}/executor` | Owner(own) | Thu hồi; nếu vault Active ⇒ random người thay thế |

**Business rules**
- Activate yêu cầu: ≥1 asset Active, **mỗi asset Active có tổng phân bổ = 100%**, mọi beneficiary được phân bổ ở trạng thái Invited/Linked.
- Executor nominate phải **eligible** (xem `handover-workflow.md` §4). Executor từ chối ⇒ Owner được thông báo; nếu sau `Executor.AcceptSlaDays` Owner không chọn người khác ⇒ random.
- Vault `UnderHandover`/`Released`/`Closed` ⇒ chặn mọi sửa đổi (409).

---

## 6. Assets — `/api/v1/vaults/{vaultId}/assets`

**Trách nhiệm:** CRUD tài sản số, dữ liệu bí mật mã hóa, tài liệu đính kèm.
**Phụ thuộc:** DigitalAssets, AssetDocuments, VaultKeys, IEncryptionService, IFileStorage, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/vaults/{vaultId}/assets` | Owner(own) | List (không có secret) |
| POST | `/vaults/{vaultId}/assets` | Owner(own) | `{ name, category, description, secret: { ...fields } }` → secret mã hóa trước khi lưu |
| GET | `/vaults/{vaultId}/assets/{assetId}` | Owner(own) | Metadata, `hasSecret`, allocations tóm tắt |
| PUT | `/vaults/{vaultId}/assets/{assetId}` | Owner(own) | Cập nhật metadata/secret + `version` |
| DELETE | `/vaults/{vaultId}/assets/{assetId}` | Owner(own) | Soft delete (thu hồi allocations) |
| GET | `/vaults/{vaultId}/assets/{assetId}/secret` | Owner(own) + step-up | Giải mã secret; audit `Asset.SecretViewed` |
| POST | `/vaults/{vaultId}/assets/{assetId}/documents` | Owner(own) | multipart `file` → metadata |
| GET | `/vaults/{vaultId}/assets/{assetId}/documents` | Owner(own) | List metadata (không storageKey) |
| GET | `/vaults/{vaultId}/assets/{assetId}/documents/{documentId}/content` | Owner(own) | Download (giải mã + kiểm SHA-256) |
| DELETE | `/vaults/{vaultId}/assets/{assetId}/documents/{documentId}` | Owner(own) | Status Removed |

**Rules:** asset phải thuộc vault trong route **và** vault thuộc actor (một query duy nhất scope cả hai). File ≤ 10 MB, allowlist PDF/PNG/JPEG/TXT, magic bytes khớp. Mọi thay đổi bị chặn khi vault đang bàn giao.

---

## 7. Beneficiaries

**Trách nhiệm:** Owner khai báo người thụ hưởng và phân bổ; người thụ hưởng liên kết tài khoản và (sau khi được cấp quyền) xem tài sản.
**Phụ thuộc:** Beneficiaries, AssetAllocations, BeneficiaryAccessGrants, OtpChallenges, Notifications, IEncryptionService, IFileStorage.

### 7.1 Owner side — `/api/v1/vaults/{vaultId}/beneficiaries`, `/allocations`

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/vaults/{vaultId}/beneficiaries` | Owner(own) | List |
| POST | `/vaults/{vaultId}/beneficiaries` | Owner(own) | `{ fullName, email, relationship, phone }` → gửi email mời |
| PUT | `/vaults/{vaultId}/beneficiaries/{beneficiaryId}` | Owner(own) | Sửa thông tin (đổi email ⇒ mời lại) |
| DELETE | `/vaults/{vaultId}/beneficiaries/{beneficiaryId}` | Owner(own) | Soft delete + revoke allocations |
| POST | `/vaults/{vaultId}/beneficiaries/{beneficiaryId}/resend-invitation` | Owner(own) | Gửi lại lời mời |
| GET | `/vaults/{vaultId}/allocations` | Owner(own) | Ma trận asset × beneficiary + tổng % |
| POST | `/vaults/{vaultId}/assets/{assetId}/allocations` | Owner(own) | `{ beneficiaryId, percentage, note }` |
| PUT | `/vaults/{vaultId}/allocations/{allocationId}` | Owner(own) | `{ percentage, note, version }` |
| DELETE | `/vaults/{vaultId}/allocations/{allocationId}` | Owner(own) | Status Revoked |

### 7.2 Beneficiary side — `/api/v1/beneficiary`

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| POST | `/beneficiary/invitations/accept` | Auth | `{ token }` — email đăng nhập phải khớp email lời mời ⇒ Linked + gán role Beneficiary |
| GET | `/beneficiary/designations` | Beneficiary | Các vault mình được chỉ định (tên Owner, trạng thái chung) — **không** có tài sản |
| POST | `/beneficiary/step-up/request` | Beneficiary | Gửi OTP step-up |
| POST | `/beneficiary/step-up/verify` | Beneficiary | `{ challengeId, code }` → `{ validUntil }` |
| GET | `/beneficiary/inheritances` | Beneficiary(grant) + step-up | Các grant của mình (asset name, category, %, case, status) |
| GET | `/beneficiary/inheritances/{grantId}` | Beneficiary(grant) + step-up | Chi tiết asset + secret giải mã (audit `Beneficiary.AssetViewed`) |
| GET | `/beneficiary/inheritances/{grantId}/documents` | Beneficiary(grant) + step-up | Tài liệu của asset được cấp |
| GET | `/beneficiary/inheritances/{grantId}/documents/{documentId}/content` | Beneficiary(grant) + step-up | Download |
| POST | `/beneficiary/inheritances/{grantId}/receipt` | Beneficiary(grant) | `{ note }` → Granted → Received |

**Business rules**
- Không được tự thụ hưởng (Beneficiary.Email ≠ email Owner; LinkedUserId ≠ OwnerId).
- Tổng % Active mỗi asset ≤ 100 (hai chữ số thập phân); beneficiary và asset cùng vault.
- **Không có grant ⇒ không có dữ liệu tài sản**, bất kể có allocation hay không. Grant chỉ tồn tại khi case đã `Approved → Released`.
- Mọi query bên Beneficiary lọc theo `grant.UserId = actor` và `grant.Status IN (Granted, Received)`.

---

## 8. Executor — `/api/v1/executor`

**Trách nhiệm:** nhận/từ chối phân công, mở case (báo tử), tiếp nhận case, nộp giấy chứng tử & bằng chứng, gửi thẩm định, hoàn tất.
**Phụ thuộc:** ExecutorAssignments, HandoverCases, HandoverDocuments, LegalReviews, LegalVerifierAssignmentService, HandoverStateMachine, IFileStorage, Notifications, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/executor/assignments` | Executor | Assignment của mình (vault name, owner name, status) |
| POST | `/executor/assignments/{assignmentId}/accept` | Executor(assigned) | PendingAcceptance → Active |
| POST | `/executor/assignments/{assignmentId}/decline` | Executor(assigned) | `{ reason }` → Declined; notify Owner |
| POST | `/executor/assignments/{assignmentId}/handover-cases` | Executor(assigned, Active) | Báo tử ⇒ mở case (`TriggerSource=ExecutorReport`, Status CollectingEvidence) |
| GET | `/executor/cases` | Executor | Case của mình (lọc status) |
| GET | `/executor/cases/{caseId}` | Executor(assigned) | Chi tiết: vault, owner, danh sách asset & beneficiary (không secret), timeline |
| POST | `/executor/cases/{caseId}/accept` | Executor(assigned) | Case do hệ thống mở: PendingExecutorAcceptance → CollectingEvidence |
| POST | `/executor/cases/{caseId}/decline` | Executor(assigned) | `{ reason }` ⇒ assignment Declined, hệ thống random người thay thế |
| POST | `/executor/cases/{caseId}/death-certificate` | Executor(assigned) | multipart `file` → DocumentType DeathCertificate (bản cũ ⇒ Superseded) |
| POST | `/executor/cases/{caseId}/documents` | Executor(assigned) | multipart `file`, `documentType` (SupportingEvidence/AdditionalInformation) |
| GET | `/executor/cases/{caseId}/documents` | Executor(assigned) | Metadata |
| GET | `/executor/cases/{caseId}/documents/{documentId}/content` | Executor(assigned) | Download |
| POST | `/executor/cases/{caseId}/submit` | Executor(assigned) | `{ note }` ⇒ PendingLegalReview; hệ thống phân công LegalVerifier |
| POST | `/executor/cases/{caseId}/complete` | Executor(assigned) | `{ note }` + tùy chọn file CompletionReport; Released → Completed |

**Rules:** chi tiết điều kiện từng bước ở `handover-workflow.md`. Executor **không** xem secret/tài liệu asset của Owner. Executor không chọn LegalVerifier.

---

## 9. Handover (tra cứu chung) — `/api/v1/handover-cases`

**Trách nhiệm:** endpoint đọc dùng chung cho các bên tham gia một case (timeline, trạng thái), tránh lặp ở từng module.
**Phụ thuộc:** HandoverCases, CaseStatusHistory, CaseAccessService.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/handover-cases/{caseId}/timeline` | Owner(own) / Executor(assigned) / LegalVerifier(assigned) / Admin | Lịch sử trạng thái (không lộ tài liệu, không lộ danh tính verifier với Owner nếu cần) |

Các hành động thay đổi trạng thái nằm ở module của từng actor (Executor, LegalVerifier, Owner `halt`, Admin).

---

## 9b. Kênh trao đổi theo hồ sơ — `/api/v1/handover-cases/{caseId}/conversation` (EXE-5)

**Trách nhiệm:** Executor và LegalVerifier được giao trao đổi tin nhắn và tài liệu xác minh trong phạm vi một hồ sơ. REST; realtime làm sau.
**Phụ thuộc:** Conversations, Messages, HandoverDocuments, CaseAccess.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/handover-cases/{caseId}/conversation/messages` | Executor(assigned) / LegalVerifier(assigned) | Tin nhắn phân trang (mới nhất trước) |
| POST | `/handover-cases/{caseId}/conversation/messages` | Executor(assigned) / LegalVerifier(assigned) | `{ content }` hoặc multipart `file` (lưu như tài liệu hồ sơ, mã hóa) |
| POST | `/handover-cases/{caseId}/conversation/read` | như trên | Đánh dấu đã đọc |

**Rules:** quyền suy ra từ hồ sơ (không có thành viên tự do); Owner/Beneficiary không đọc được; kênh khóa (chỉ đọc) khi hồ sơ Completed/Rejected/Cancelled; mọi file gửi trong kênh được audit.

## 10. LegalVerifier — `/api/v1/legal`

**Trách nhiệm:** thẩm định hồ sơ được phân công.
**Phụ thuộc:** HandoverCases, HandoverDocuments, LegalReviews, HandoverStateMachine, BeneficiaryAccessGrantService, Notifications, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/legal/cases` | LegalVerifier | Case được giao (lọc status) |
| GET | `/legal/cases/{caseId}` | LegalVerifier(assigned) | Vault, owner, executor, danh sách asset/allocation (không secret), các vòng review |
| GET | `/legal/cases/{caseId}/documents` | LegalVerifier(assigned) | Metadata bằng chứng |
| GET | `/legal/cases/{caseId}/documents/{documentId}/content` | LegalVerifier(assigned) | Download |
| POST | `/legal/cases/{caseId}/approve` | LegalVerifier(assigned) | `{ comment }` ⇒ **ký xác nhận điện tử (LEG-3)** bằng khóa của verifier, lưu `DIGITAL_SIGNATURES` ⇒ Approved → (tự động) Released, tạo grants |
| POST | `/legal/cases/{caseId}/documents/{documentId}/verify-signature` | LegalVerifier(assigned) | **LEG-2** xác thực chữ ký số của tài liệu qua `ISignatureService` (mock) → `{ valid, signer, algorithm }` |
| GET | `/legal/history` | LegalVerifier | **LEG-4** các hồ sơ đã quyết định, trạng thái pháp lý |
| POST | `/legal/cases/{caseId}/reject` | LegalVerifier(assigned) | `{ comment }` bắt buộc ⇒ Rejected |
| POST | `/legal/cases/{caseId}/request-info` | LegalVerifier(assigned) | `{ comment }` bắt buộc ⇒ AdditionalInfoRequested |

**Rules:** chỉ quyết định khi case `PendingLegalReview` và verifier là người được giao của vòng hiện tại; approve yêu cầu có DeathCertificate Active. Verifier không được là Owner/Beneficiary/Executor của vault.

---

## 11. Notifications — `/api/v1/notifications`

**Trách nhiệm:** thông báo in-app của chính user (email gửi song song qua dispatcher).
**Phụ thuộc:** Notifications.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/notifications` | Auth | `?isRead=&page=` — chỉ của mình |
| GET | `/notifications/unread-count` | Auth | `{ count }` |
| POST | `/notifications/{notificationId}/read` | Auth (own) | 204 |
| POST | `/notifications/read-all` | Auth | 204 |

Nội dung thông báo không chứa dữ liệu nhạy cảm (không tên tài sản bí mật, không link chứa token dài hạn).

---

## 12. Admin — `/api/v1/admin`

**Trách nhiệm:** quản lý user/role, tài khoản chuyên môn (Executor/LegalVerifier), can thiệp workflow có kiểm soát, cấu hình hệ thống.
**Phụ thuộc:** Users, UserRoles, ProfessionalProfiles, ExecutorAssignments, HandoverCases, SystemSettings, AuditLog.

| Method | Path | Mô tả |
| --- | --- | --- |
| GET | `/admin/users` | Lọc role/status/search, phân trang |
| GET | `/admin/users/{userId}` | Chi tiết (không hash/secret) |
| POST | `/admin/users` | Tạo tài khoản Executor/LegalVerifier/Admin `{ fullName, email, role, profile }` ⇒ gửi email đặt mật khẩu |
| PUT | `/admin/users/{userId}/roles` | `{ roles[] }` — không cho tự bỏ role Admin của chính mình; đổi SecurityStamp |
| POST | `/admin/users/{userId}/lock` | `{ reason }` ⇒ revoke mọi refresh token |
| POST | `/admin/users/{userId}/unlock` | |
| PUT | `/admin/users/{userId}/professional-profile` | `{ maxActiveCases, isAcceptingCases, licenseNumber, organization }` |
| GET | `/admin/handover-cases` | Tất cả case, lọc status |
| GET | `/admin/handover-cases/{caseId}` | Chi tiết (không secret asset) |
| POST | `/admin/handover-cases/{caseId}/reassign-executor` | `{ executorUserId? , reason }` — không truyền ⇒ random eligible |
| POST | `/admin/handover-cases/{caseId}/reassign-verifier` | `{ reason }` ⇒ hệ thống chọn verifier khác |
| POST | `/admin/handover-cases/{caseId}/cancel` | `{ reason }` — kể cả sau Approved (revoke grants) |
| GET | `/admin/settings` | SystemSettings |
| PUT | `/admin/settings/{key}` | `{ value }` (validate theo key) |
| GET | `/admin/stats` | Thống kê tổng quan |
| GET | `/admin/rbac-matrix` | **ADM-1** ma trận quyền theo role (chỉ đọc, role cố định) |
| GET | `/admin/security-alerts` | **ADM-2** cảnh báo truy cập bất thường (lọc severity/status) |
| POST | `/admin/security-alerts/{alertId}/resolve` | `{ note }` |
| GET/PUT | `/admin/settings/encryption`, `/admin/settings/backup`, `/admin/settings/dead-man-switch` | **ADM-3** chính sách (lưu `SYSTEM_SETTINGS`) |
| GET | `/admin/integrations` | **ADM-4** eKYC, chữ ký số, công chứng điện tử: bật/tắt, nhà cung cấp (mock) |
| POST | `/admin/integrations/{code}/check` | Kiểm tra kết nối (mock trả trạng thái) |

**Quyền:** tất cả `Admin`. **Rules:** Admin **không** xem secret asset hay nội dung file của Owner; mọi hành động Admin audit với `reason` bắt buộc khi can thiệp case. Không có role Staff để gán.

---

## 13. Audit — `/api/v1/admin/audit-logs`

**Trách nhiệm:** tra cứu nhật ký kiểm toán (chỉ đọc).
**Phụ thuộc:** AuditLogs.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/admin/audit-logs` | Admin | Lọc `actorUserId, action, entityType, entityId, outcome, from, to`, phân trang |
| GET | `/admin/audit-logs/{id}` | Admin | Chi tiết |
| GET | `/me/activity` | Auth | (Xem §3) — log của chính mình |

**Rules:** không có endpoint sửa/xóa audit. Ghi audit cho cả hành động bị từ chối quan trọng (`Outcome=Denied`, ví dụ người không được giao cố upload giấy chứng tử).

### Danh mục audit action tối thiểu

`Auth.Registered`, `Auth.LoginSucceeded`, `Auth.LoginFailed`, `Auth.LockedOut`, `Auth.RefreshTokenReuseDetected`, `Auth.PasswordChanged`, `Auth.TwoFactorChanged`, `Vault.Created/Updated/Deleted/Activated`, `Asset.Created/Updated/Deleted/SecretViewed`, `AssetDocument.Uploaded/Removed/Downloaded`, `Beneficiary.Added/Removed/Linked`, `Allocation.Changed`, `Executor.Nominated/RandomAssigned/Accepted/Declined/Revoked/Reassigned`, `ProofOfLife.Confirmed/Warning/Triggered`, `Handover.Opened/Accepted/Halted/Cancelled`, `Handover.DeathCertificateUploaded`, `Handover.DocumentUploaded`, `Handover.Submitted`, `Legal.VerifierAssigned/Approved/Rejected/InfoRequested`, `Handover.Released/Completed`, `Beneficiary.AssetViewed/DocumentDownloaded/ReceiptConfirmed`, `Admin.UserCreated/RolesChanged/UserLocked/SettingChanged/CaseReassigned/CaseCancelled`.
