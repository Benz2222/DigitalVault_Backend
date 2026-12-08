# Implementation Roadmap — DigitalVault Backend

> Trạng thái: **Approved — user chốt 01/12/2026**. Sprint hiện tại: **Sprint 0 — hoàn tất** (blueprint, khung solution, hạ tầng transaction). Tiếp theo: Sprint 1.
> Mỗi sprint kết thúc khi: `dotnet build` sạch, `dotnet test` pass, `code-reviewer` không còn finding Critical/High, tài liệu `docs/architecture/` được cập nhật nếu contract thay đổi.

## Tổng quan

Kiến trúc: **Traditional 3-Layer** (API → BLL → DAL). Mỗi sprint theo cùng thứ tự: entity + configuration + repository + migration (**DAL**) → DTO + service + rules + audit (**BLL**) → controller + API validation (**API**) → test (**DigitalVault.Tests**). File ownership khi giao cho agent chia theo layer/module để tránh hai agent sửa cùng một file.

| Sprint | Mục tiêu | Phụ thuộc |
| --- | --- | --- |
| 0 | Architecture & project setup | — |
| 1 | Backend foundation | 0 |
| 2 | Authentication & Profile | 1 |
| 3 | Vault & Asset (mã hóa, file) | 2 |
| 4 | Beneficiary & Executor assignment | 3 |
| 5 | Handover workflow & LegalVerifier & Beneficiary access | 4 |
| 6 | Proof-of-life, Notifications (email) & Audit query | 5 |
| 7 | Admin | 4, 5, 6 |
| 8 | Security testing & final integration | tất cả |

Điều chỉnh so với gợi ý ban đầu: **AuditLog writer và Notification in-app được làm sớm** (Sprint 1 & 4) vì các workflow ở Sprint 3–5 bắt buộc ghi audit trong cùng transaction; Sprint 6 chỉ còn job, email và API tra cứu. Một phần Admin (tạo tài khoản Executor/LegalVerifier) cần ở Sprint 4 nên làm bản tối thiểu bằng seeder, đầy đủ ở Sprint 7.

---

## Sprint 0 — Architecture & project setup

**Goal:** Có blueprint được duyệt và khung solution rỗng chạy được.

**Tasks**
1. ✅ Tạo subagents `.claude/agents/*`, `CLAUDE.md`, tài liệu `docs/architecture/*`.
2. ✅ User review blueprint; đã chốt D1–D6 và R1–R12 (01/12/2026).
3. ✅ Tạo solution 3-Layer theo `backend-architecture.md` §3: `DigitalVault.API`, `DigitalVault.BLL`, `DigitalVault.DAL`, `DigitalVault.Tests`; reference API → BLL → DAL; target **.NET 10**, `Directory.Build.props` (nullable, implicit usings), `.editorconfig`, `.gitignore` cho .NET, `global.json` pin SDK. Thử `DisableTransitiveProjectReferences` cho API.
4. ✅ Thiết lập User Secrets cho API project (chỉ có `UserSecretsId`, chưa đặt giá trị).
5. ✅ Hạ tầng **database transaction**: `IUnitOfWork`/`UnitOfWork` (DAL), `ITransactionManager` (BLL), exception mapping + `GlobalExceptionHandler` (API), `/health`. 75 test (unit, integration LocalDB, API, architecture) pass; đã code review và sửa các finding.
6. ✅ Scaffold model từ `DigitalVaultDB` rồi chuyển sang code-first; sửa các mục nền tảng của schema (Q5) theo `docs/database/foundation-model-changes.md` — 260 test pass.

**Suggested subagents:** `architect` (review lại blueprint nếu có thay đổi), `backend-dev` (task 3–4), `code-reviewer`.
**Acceptance criteria:** blueprint được user duyệt; `dotnet build` solution rỗng thành công; reference đúng API → BLL → DAL (API không reference trực tiếp DAL); không có secret trong repo.
**Test requirements:** trong `DigitalVault.Tests`: 1 unit test, 1 integration test "smoke" (WebApplicationFactory gọi `/health` trả 200) và 1 architecture test (assembly API không tham chiếu namespace `DigitalVault.DAL`).

---

## Sprint 1 — Backend foundation

**Goal:** Hạ tầng dùng chung để các module sau chỉ việc thêm use case.

**Tasks**
- Options + `ValidateOnStart` (Jwt, Encryption, Storage, Smtp, Google, RateLimit, ProofOfLife).
- `GlobalExceptionHandler` + ProblemDetails + bộ exception nghiệp vụ + mã lỗi.
- Correlation ID middleware, security headers, CORS allowlist, rate limiter policies (khung).
- **API:** FluentValidation + `ValidationFilter`, `ICurrentUser` từ claims.
- **BLL:** `IClock`, `IRandomProvider`, `PagedResult<T>`, bộ exception, `IAuditService` (ghi audit trong cùng unit of work), `AddBusinessLogic(connectionString)`.
- **DAL:** `AppDbContext`, conventions (enum string, Restrict delete, UTC, audit columns, append-only guard, soft-delete filter), `IUnitOfWork`, `AddDataAccess(connectionString)`.
- **DAL:** entities & configurations `Users`, `Roles`, `UserRoles`, `AuditLogs`, `SystemSettings`; repositories `IUserRepository`, `IAuditLogRepository`, `ISettingsRepository`; seed Roles (không Staff) & settings mặc định.
- Migration `InitialCreate` (review SQL trước khi apply vào DB dev local).
- Health check `/health`.

**Dependencies:** Sprint 0.
**Suggested subagents:** `database-designer` (review configs/migration), `backend-dev`, `tester`, `code-reviewer`.
**Acceptance criteria:** DB dev tạo được từ migration; Roles đúng 5 giá trị; exception → ProblemDetails đúng mã; app fail fast khi thiếu secret bắt buộc; audit không update/delete được.
**Test requirements:** unit test exception mapping, append-only guard, enum conversion; integration test pipeline lỗi (400/404/409/500 không lộ stack trace), rate limiter trả 429.

---

## Sprint 2 — Authentication & Profile

**Goal:** Người dùng đăng ký, xác minh, đăng nhập an toàn bằng password/Google, có 2FA và refresh token.

**Tasks**
- Entities: `ExternalLogins`, `RefreshTokens`, `OtpChallenges`, `UserTwoFactors`.
- Password hashing (`PasswordHasher<User>`), password policy, lockout.
- OTP service (CSPRNG, HMAC hash, TTL, attempts, cooldown) + `IEmailSender` (fake ở dev/test).
- JWT service (claims, security stamp check trong `OnTokenValidated`), refresh token xoay vòng + reuse detection.
- Endpoints Auth (§2 `api-design.md`) và `/me` (§3): profile, đổi mật khẩu, TOTP/Email 2FA, sessions, `/me/activity` (khung).
- Google ID token login.
- Authorization policies theo role.
- Rate limit `auth`, `otp`.

**Dependencies:** Sprint 1.
**Suggested subagents:** `architect` (review luồng token/2FA trước khi code), `backend-dev`, `tester`, `code-reviewer` (bắt buộc security review).
**Acceptance criteria:** đăng ký luôn là Owner; chưa verify email không login được; 2FA không bị bỏ qua qua Google; refresh token reuse revoke cả family; đổi mật khẩu vô hiệu token cũ; không có token/OTP/hash trong log và response.
**Test requirements:** happy path từng flow; sai mật khẩu/lockout; OTP hết hạn/sai quá số lần/dùng lại; TOTP replay; refresh reuse; token sau đổi mật khẩu ⇒ 401; Google token sai `aud`/chưa verify email (validator fake); 429.

---

## Sprint 3 — Vault & Asset management

**Goal:** Owner quản lý vault, asset với dữ liệu bí mật mã hóa và tài liệu đính kèm.

**Tasks**
- Entities: `Vaults`, `VaultKeys`, `DigitalAssets`, `AssetDocuments`.
- `IEncryptionService` (AES-256-GCM, envelope DEK/KEK có version).
- `IFileStorage` (local, mã hóa stream, storage key ngẫu nhiên, ngoài web root) + `FileUploadValidator` (size, allowlist, magic bytes).
- DAL: `IVaultRepository`, `IAssetRepository` (query có tham số `ownerId`). BLL: `VaultAccess` (kiểm tra ownership), `IFileStorage` dùng ở BLL sau khi mã hóa.
- Endpoints Vault (trừ executor, không có activate) và Assets (§5, §6); Owner xem secret không cần step-up OTP (chốt 03/12/2026). Đợt 1 (vault/asset CRUD, secret, tạo phân bổ) và đợt 2 (document đính kèm, hướng dẫn bàn giao) đã xong 03/12/2026. Đợt 4 (03/12/2026): proof-of-life GET/confirm/settings, `/me/activity`, access-log (OWN-5), `GET /vaults/{v}/executor`, `GET /owner/handover-cases`; chưa làm: dashboard, readiness, job quá hạn, halt, nominate/revoke executor.
- Audit cho mọi thao tác.

**Dependencies:** Sprint 2 (auth, OTP step-up).
**Suggested subagents:** `database-designer`, `backend-dev`, `tester`, `code-reviewer`.
**Acceptance criteria:** secret không bao giờ nằm plain trong DB/log; Owner A không đọc/sửa được vault/asset/document của Owner B (404); file sai loại/quá lớn bị chặn; download kiểm SHA-256; RowVersion chống ghi đè.
**Test requirements:** unit test mã hóa (round-trip, tamper ⇒ lỗi, KEK version); integration IDOR giữa 2 Owner cho mọi endpoint; upload sai magic bytes/413/415; concurrency 409.

---

## Sprint 4 — Beneficiary & Executor

**Goal:** Owner phân bổ tài sản cho người thụ hưởng, có Executor (nominate hoặc random). Không có bước kích hoạt vault (vault tạo ra là `Active`).

**Tasks**
- Dùng entity có sẵn: `BeneficiaryAssignment`, `ExecutorAssignment`, `Notification`. Hồ sơ nghề nghiệp (B3) để tới Sprint 7; cách làm tạm ở `docs/database/database-review.md` §6.2.
- Dữ liệu mẫu tài khoản Executor/LegalVerifier cho môi trường dev (chưa có hồ sơ nghề nghiệp).
- Phân bổ bằng `{ email, percentage }` cho từng tài sản hoặc cả kho: email phải thuộc tài khoản Active, server gán thêm role Beneficiary, tổng ≤ 100%. Không có lời mời.
- `ExecutorEligibilityRules` + `EligibleExecutorQuery` + `ExecutorSelectionService` (random CSPRNG, transaction).
- Vault readiness, nominate/revoke Executor (random Executor khi mở hồ sơ bàn giao nếu Owner chưa chọn; không còn activate), `/owner/executors/eligible`.
- Executor: list/accept/decline assignment.
- `INotificationService` (in-app; email qua fake sender) + endpoints Notifications.

**Dependencies:** Sprint 3.
**Suggested subagents:** `architect` (eligibility/random), `database-designer` (filtered unique, concurrency), `backend-dev`, `tester`, `code-reviewer`.
**Acceptance criteria:** không thể tự thụ hưởng; tổng phân bổ không vượt 100% kể cả request song song; random chỉ chọn người eligible và lưu `CandidatePoolSize`; không có ứng viên khi mở hồ sơ ⇒ 422/Admin xử lý, vault không bị ảnh hưởng; một vault tối đa 1 assignment hiệu lực.
**Test requirements:** unit test từng điều kiện eligibility; random với `IRandomProvider` fake (chọn đúng index, không bao giờ chọn người bị loại); integration: nominate người không eligible ⇒ 422; 2 allocation song song ⇒ 1 bị 409; Beneficiary chưa có grant không thấy tài sản.

---

## Sprint 5 — Handover workflow & LegalVerifier

**Goal:** Luồng bàn giao end-to-end từ báo tử đến Beneficiary nhận tài sản.

**Tasks**
- Dùng entity có sẵn: `HandoverRequest`, `HandoverCase` (quyền truy cập của Beneficiary), `HandoverDocument`, `LegalVerification`, `DigitalSignature`, `BeneficiaryReceipt`.
- Migration: lịch sử trạng thái hồ sơ (B5) làm đầu tiên; khóa ký của LegalVerifier (B15) trước LEG-3; cột file trong `MESSAGES` (B11) khi làm EXE-5.
- BLL: `HandoverStateMachine` (`Workflow/`) + `CaseAccess`, `GrantAccess` (`Access/`). DAL: `IHandoverCaseRepository` (query scope theo executor/verifier/beneficiary).
- Executor: mở case (ExecutorReport), accept/decline case, death certificate, documents, submit, complete.
- `LegalVerifierAssignmentService` (random eligible, không xung đột lợi ích, giữ verifier giữa các vòng).
- LegalVerifier: list/detail/documents/approve/reject/request-info.
- Release: tạo grants, cập nhật vault, notify.
- Beneficiary: step-up OTP, inheritances, documents, receipt.
- Owner: halt case, list cases; timeline chung.
- **EXE-5** kênh trao đổi theo hồ sơ (REST, `CONVERSATIONS`/`MESSAGES`, file đính kèm). **EXE-2** Executor đọc hướng dẫn bàn giao. **EXE-4** tiến độ theo từng tài sản.
- **LEG-2/LEG-3** `ISignatureService` (mock xác thực chữ ký tài liệu) + ký xác nhận khi Approve bằng khóa của verifier. **BEN-2** `IKycProvider` (mock) trước lần xem đầu.

**Dependencies:** Sprint 4.
**Suggested subagents:** `architect` (bắt buộc trước khi code), `database-designer`, `backend-dev` (có thể chia: Executor side / Legal side / Beneficiary side với file ownership riêng), `tester`, `code-reviewer`.
**Acceptance criteria:** chỉ Executor được giao upload được giấy chứng tử (Owner, Executor khác, Verifier ⇒ bị chặn + audit Denied); submit thiếu giấy chứng tử ⇒ 409; Beneficiary không truy cập được gì trước In_Progress và chỉ thấy asset trong grant của mình; mọi transition có history + audit; quyết định đồng thời ⇒ 1 thành công.
**Test requirements:** unit test toàn bộ bảng transition (hợp lệ & không hợp lệ); integration end-to-end happy path; nhánh request-info → resubmit; reject; Owner halt; Executor decline ⇒ random người mới; IDOR cho Executor/Verifier/Beneficiary khác; concurrency approve/reject song song.

---

## Sprint 6 — Proof-of-life, Notifications & Audit

**Goal:** Tự động hóa dead-man switch, email thật, tra cứu audit.

**Tasks**
- `ProofOfLifeSettings` + endpoints Owner (§4) + `ProofOfLifeJob` (nhắc, Warning, Triggered ⇒ mở case `ProofOfLifeOverdue`).
- `HandoverTimeoutJob` (Executor quá SLA ⇒ reassign).
- SMTP `IEmailSender` (MailKit) + `EmailDispatchJob` (Channel, retry giới hạn), template email.
- Audit query API (`/admin/audit-logs`, `/me/activity` đầy đủ) + **OWN-5** `/owner/vaults/{id}/access-log`.
- **ADM-2** `SecurityAlertJob` quét `AUDIT_LOGS` theo luật → `SECURITY_ALERTS`, báo Admin.

**Dependencies:** Sprint 5.
**Suggested subagents:** `backend-dev`, `tester`, `code-reviewer`.
**Acceptance criteria:** job dùng `IClock` (test được bằng thời gian giả); trigger không tạo case trùng; Owner xác nhận còn sống reset trạng thái; email lỗi không làm hỏng transaction nghiệp vụ; audit query phân trang & lọc đúng.
**Test requirements:** unit test job với clock giả (trước hạn / warning / triggered / đã có case mở); integration audit filter; email sender fake ghi nhận đúng nội dung (không chứa secret).

---

## Sprint 7 — Admin

**Goal:** Quản trị hệ thống đầy đủ.

**Tasks**
- Migration hồ sơ nghề nghiệp (B3), rồi bổ sung tiêu chí "profile đã xác minh" vào `ExecutorEligibilityRules` và `LegalVerifierEligibilityRules`.
- User management (list/detail/create professional accounts/roles/lock/unlock/profile).
- Case management (list/detail/reassign executor/reassign verifier/cancel có lý do, revoke grants nếu cần).
- SystemSettings GET/PUT có validate; stats.
- **ADM-1** ma trận quyền (chỉ đọc); **ADM-2** xem/xử lý cảnh báo; **ADM-3** chính sách mã hóa/sao lưu/Dead Man's Switch; **ADM-4** quản lý tích hợp (mock + kiểm tra kết nối).

**Dependencies:** Sprint 4–6.
**Suggested subagents:** `architect` (quyền can thiệp workflow), `backend-dev`, `tester`, `code-reviewer`.
**Acceptance criteria:** Admin không xem được secret/nội dung file của Owner; không tự bỏ role Admin cuối cùng; không gán được role không tồn tại (không có Staff); mọi hành động Admin audit kèm lý do; khóa user revoke refresh token.
**Test requirements:** 403 cho non-Admin trên toàn bộ `/admin/*`; reassign/cancel đúng transition; settings validate.

---

## Sprint 8 — Security testing & final integration

**Goal:** Hệ thống sẵn sàng demo/bảo vệ đồ án.

**Tasks**
- Ma trận authorization: mọi endpoint × mọi role × (own / không own) — test tự động.
- Rà soát OWASP API Top 10 (BOLA/IDOR, broken auth, excessive data exposure, rate limit, mass assignment, injection).
- Kiểm tra secrets/log/response không lộ dữ liệu nhạy cảm; headers; CORS.
- Kiểm tra migration script idempotent; seed demo data (script riêng, không chạy trên DB thật).
- Swagger mô tả đủ; cập nhật tài liệu; checklist triển khai.

**Dependencies:** tất cả.
**Suggested subagents:** `tester` (ma trận auth), `code-reviewer` (security review toàn bộ), `backend-dev` (sửa lỗi), `architect` (đánh giá rủi ro còn lại).
**Acceptance criteria:** 0 finding Critical/High mở; toàn bộ test pass; luồng demo end-to-end chạy được trên DB sạch.
**Test requirements:** authorization matrix test; regression suite đầy đủ; test tamper file/ciphertext; test token hết hạn/giả mạo.

---

## Phase sau (ngoài scope hiện tại — user xác nhận sẽ phát triển sau)

- ~~Subscription / Payment (VNPay)~~ — **đã implement 08/12/2026** (gói Free/Premium, hạn mức vault/dung lượng, thanh toán VNPay sandbox; xem `api-design.md` §12b).
- Realtime (SignalR) cho kênh trao đổi; chat ngoài phạm vi hồ sơ.
- Tích hợp thật eKYC / CA chữ ký số / công chứng điện tử, xoay KEK tự động, lưu trữ cloud (Blob/S3), job scheduler nhiều instance.

---

## Quyết định đã chốt (01/12/2026)

| # | Quyết định |
| --- | --- |
| D1 | Runtime **.NET 10 LTS** (thay .NET 8 đã hết hỗ trợ) |
| D2 | Subscription/Payment và Chat để phase sau — **Subscription/Payment (VNPay) đã làm 08/12/2026**, Chat vẫn để sau |
| D3 | Random Executor khi Owner không chỉ định (và khi cần thay thế); không còn bước "kích hoạt vault" (vault tạo ra là `Active`), random diễn ra khi mở hồ sơ bàn giao nếu Owner chưa chọn (module Executor làm) |
| D4 | LegalVerifier **do hệ thống phân công** (random eligible, không xung đột lợi ích) |
| D5 | **Traditional 3-Layer Architecture**: `DigitalVault.API` → `DigitalVault.BLL` → `DigitalVault.DAL`, test project `DigitalVault.Tests`; không Clean Architecture/CQRS/MediatR/DDD/microservices |
| D6 | DTO đặt ở BLL, API dùng lại làm request/response; repository theo nhóm nghiệp vụ + `IUnitOfWork` trong DAL |

## Quyết định thiết kế đã chốt (R1–R12, 01/12/2026)

| # | Quyết định |
| --- | --- |
| R1 | Ranh giới API–DAL: architecture test **bắt buộc** + thử `DisableTransitiveProjectReferences` ở Sprint 0 |
| R2 | ~~Khóa chính GUID~~ → **thay bằng Q2 (01/12/2026): giữ `int IDENTITY`** theo DB scaffold |
| R3 | ~~Mời qua email~~ → **thay bằng Q3 (01/12/2026): Beneficiary bắt buộc có tài khoản** |
| R4 | Owner được **halt** hồ sơ trước Approved, bắt buộc step-up OTP |
| R5 | Cooling-off Approved → Released: **0 giờ**, cấu hình được (`Release.CoolingOffHours`) |
| R6 | Proof-of-life mặc định **90 ngày + 30 ngày ân hạn**; quá hạn chỉ mở hồ sơ, không tự bàn giao |
| R7 | Integration test dùng **SQL Server LocalDB** |
| R8 | Bật **`READ_COMMITTED_SNAPSHOT`** (chỉ áp dụng khi còn ở SQL Server; PostgreSQL mặc định MVCC) |
| R9 | **Không lưu** CCCD/số định danh ở MVP |
| R10 | Executor có **7 ngày** để nhận; tối đa **10** phân công hiệu lực/người |
| R11 | Beneficiary truy cập **không giới hạn** sau Completed, đến khi Admin revoke |
| R12 | **Không dùng** AutoMapper, Serilog ở MVP (mapping viết tay, `ILogger` built-in) |

Không còn quyết định nào đang chờ. Thay đổi về sau phải được user duyệt và ghi lại ở đây.
