# API Design — DigitalVault (Blueprint)

> Trạng thái: **Approved — user chốt 01/12/2026** (Sprint 0). Đã implement: Auth, Me (§2–3) và Owner đợt 1–4 — Vault CRUD, Asset CRUD + secret, phân bổ, tài liệu đính kèm, hướng dẫn bàn giao, activity/access-log, proof-of-life và danh sách case của Owner (§5, §6, §7.1 — xem "Đã implement (Owner đợt 1)" cuối §7.1). Các phần còn lại chưa implement.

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
| Lỗi | ProblemDetails `{ type, title, status, detail, code, traceId, errors? }` (`application/problem+json`) |
| Tài liệu API | `/swagger/v1/swagger.json` (Development hoặc `Swagger__Enabled=true`) mô tả enum, giới hạn độ dài, mã thành công và mọi `code` lỗi theo endpoint (metadata từ BLL/`Swagger/ErrorCatalog.cs`; thêm `code` mới ở service thì cập nhật catalog) |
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

`Public` · `Auth` (mọi user đăng nhập) · `Owner(own)` = role Owner **và** sở hữu resource · `Executor(assigned)` = role Executor **và** assignment hiệu lực với vault/case · `LegalVerifier(assigned)` = được phân công case · `Beneficiary(grant)` = có dòng `HANDOVER_CASES` của chính mình (`In_Progress`/`Received`) · `Admin`.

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

**Đã implement (Login hoàn chỉnh, 02/12/2026):** toàn bộ bảng trên (`register`, `verify-email`, `resend-verification`, `login`, `2fa/verify`, `2fa/resend`, `google`, `refresh`, `logout`, `password/forgot`, `password/reset`) và toàn bộ §3 trừ `GET /me/activity` (để sau). `id`/`userId` là số nguyên (khóa `int`), không phải GUID. Hình dạng request/response và mã lỗi chi tiết của phần 2/3 nằm ở "Hợp đồng chi tiết (phần 2/3)" cuối §3. `register` trả 201 không kèm `Location` (chưa có endpoint đọc user theo id). Rate limit: `register/login/refresh/logout` dùng policy `auth` (10/phút/IP), `verify-email/resend-verification` dùng `otp` (5/phút/IP); vượt giới hạn ⇒ 429 `RATE_LIMITED` + `Retry-After`.

**Mật khẩu mới (register, sau này reset/change):** 12–128 ký tự, có ít nhất một chữ và một chữ số (một hằng số `PasswordPolicy.MinLength` trong BLL). `login` **không** áp dụng mức tối thiểu (chỉ tối đa 128), nên mật khẩu ngắn sai vẫn trả 401 `INVALID_CREDENTIALS`.

**Mã lỗi Auth** (ProblemDetails `code`):

| HTTP | `code` | Khi nào |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | Sai định dạng/độ dài/chính sách mật khẩu; thiếu hoặc sai JSON body (`errors` theo field, camelCase) |
| 400 | `INVALID_OTP` | `verify-email` với mã sai / hết hạn / quá 5 lần thử / email không tồn tại (cùng một phản hồi) |
| 401 | `UNAUTHENTICATED` | Thiếu/sai/hết hạn access token, user không còn Active, `sstamp` không khớp |
| 401 | `INVALID_CREDENTIALS` | Sai email hoặc sai mật khẩu (không phân biệt) |
| 401 | `ACCOUNT_LOCKED_OUT` | 5 lần sai liên tiếp ⇒ khóa 15 phút (kể cả khi nhập đúng mật khẩu); lần sai thứ 5 vẫn trả `INVALID_CREDENTIALS` |
| 401 | `EMAIL_NOT_VERIFIED` | Mật khẩu đúng nhưng user còn `PendingVerification` |
| 401 | `ACCOUNT_DISABLED` | Mật khẩu đúng nhưng user `Locked`/`Disabled` |
| 401 | `INVALID_REFRESH_TOKEN` | Refresh token không tồn tại / hết hạn / đã thu hồi / user không Active / thua race refresh đồng thời |
| 401 | `REFRESH_TOKEN_REUSED` | Dùng lại token đã xoay: cả family bị thu hồi |
| 403 | `FORBIDDEN` | Đã đăng nhập nhưng sai role (policy) |
| 409 | `EMAIL_ALREADY_EXISTS` | Email đã đăng ký (kể cả khác hoa/thường, khoảng trắng; kể cả race unique index) |
| 429 | `RATE_LIMITED` | Vượt rate limit |

`GET /api/v1/me` (Auth) → 200 `ProfileDto` (xem §3; superset của `{ id, fullName, email, roles[] }`, roles là role HIỆN TẠI trong DB). `verify-email`/`resend-verification`: `code` là chuỗi 6 chữ số; `resend-verification` luôn 204 (có cooldown 60 giây, trong lúc cooldown không gửi mail mới). `logout` luôn 204 nhưng chỉ thu hồi family nếu token thuộc người gọi.

**Business rules**
- Đăng ký luôn gán role **Owner**; không nhận role từ client (trường `role` trong body bị bỏ qua). Chưa xác minh email ⇒ không login được.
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
| POST | `/me/2fa/email/setup` | Auth | Gửi mã email để bật 2FA email → 204 |
| POST | `/me/2fa/email/enable` | Auth | `{ code }` → `{ recoveryCodes[], tokens }` |
| POST | `/me/2fa/disable/request-code` | Auth | Gửi mã email để tắt 2FA email → 204 |
| POST | `/me/2fa/disable` | Auth | `{ password?, code }` → `TokenResponse` |
| POST | `/me/password/request-code` | Auth | Gửi mã email cho luồng đặt mật khẩu lần đầu → 204 |
| GET | `/me/sessions` | Auth | Danh sách refresh token còn hiệu lực (thiết bị, IP, thời gian) |
| DELETE | `/me/sessions/{sessionId}` | Auth (own) | Revoke một phiên |
| GET | `/me/activity` | Auth | AuditLog của chính mình (phân trang) |

**Rules:** đổi mật khẩu/2FA ⇒ đổi `SecurityStamp`; không trả TOTP secret sau khi đã bật; không trả hash/token.

### Hợp đồng chi tiết (phần 2/3, đã implement 02/12/2026)

Mọi endpoint `/me/*` cần `Authorization: Bearer`; actor luôn lấy từ JWT. JSON camelCase.

**Hình dạng**

| Endpoint | Request | Response |
| --- | --- | --- |
| `GET /me` | — | 200 `{ id, fullName, email, phone, roles[], hasPassword, twoFactorEnabled, twoFactorMethod ("Totp"/"Email"/null), googleLinked }` |
| `PUT /me` | `{ fullName, phone }` (email/roles không sửa được) | 200 `ProfileDto` |
| `PUT /me/password` | `{ currentPassword, newPassword }` | 200 `TokenResponse` mới (mọi phiên khác bị thu hồi, phiên hiện tại được thay) |
| `POST /me/password/request-code` | — | 204 (chỉ tài khoản chưa có mật khẩu) |
| `POST /me/password` | `{ code, newPassword }` | 200 `TokenResponse` |
| `GET /me/2fa` | — | 200 `{ enabled, method, recoveryCodesRemaining, totpSetupPending }` |
| `POST /me/2fa/totp/setup` | `{ password? }` (bắt buộc nếu tài khoản có mật khẩu) | 200 `{ otpauthUri, manualKey }` (secret chưa bật; gọi lại sẽ thay secret tạm) |
| `POST /me/2fa/totp/enable` | `{ code }` | 200 `{ recoveryCodes[10] ("XXXXX-XXXXX"), tokens: TokenResponse }` — mã khôi phục chỉ hiện một lần |
| `POST /me/2fa/email/setup` | — | 204 (gửi mã 6 số tới email tài khoản) |
| `POST /me/2fa/email/enable` | `{ code }` | 200 như `totp/enable` |
| `POST /me/2fa/disable/request-code` | — | 204 (chỉ khi phương thức đang bật là Email) |
| `POST /me/2fa/disable` | `{ password?, code }`; `code` = mã TOTP/email hiện tại hoặc mã khôi phục | 200 `TokenResponse` mới |
| `GET /me/sessions` | — | 200 `[{ id, ip, userAgent, createdAt, lastUsedAt, expiresAt, isCurrent }]` |
| `DELETE /me/sessions/{sessionId}` | — | 204 |

Auth công khai bổ sung: `POST /auth/login` và `POST /auth/google` trả **202** `{ challengeId, method: "Totp"|"Email" }` khi tài khoản bật 2FA (chưa có token). Bước 2: `POST /auth/2fa/verify { challengeId, code }` → 200 `TokenResponse`; `code` là TOTP 6 số, mã email 6 số, hoặc mã khôi phục (`XXXXX-XXXXX`, không phân biệt hoa/thường và dấu gạch). `POST /auth/2fa/resend { challengeId }` → 204 (chỉ Email; luôn 204). `challengeId` hết hạn sau 5 phút, tối đa 5 lần thử, dùng một lần. `POST /auth/google { idToken }` → 200/202. `POST /auth/password/forgot { email }` → luôn 204. `POST /auth/password/reset { email, code, newPassword }` → 204, thu hồi mọi phiên.

`sessionId` = `sid` trong access token = family của refresh token. Thu hồi phiên hiện tại bằng `DELETE` cũng được (client sẽ phải đăng nhập lại). Phiên của người khác ⇒ 404.

**Mã lỗi bổ sung** (ProblemDetails `code`)

| HTTP | `code` | Khi nào |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | Sai định dạng/chính sách mật khẩu |
| 400 | `INVALID_OTP` | Mã reset/đặt mật khẩu sai, hết hạn, quá 5 lần (cùng một phản hồi, kể cả email không tồn tại) |
| 400 | `INVALID_PASSWORD` | Mật khẩu hiện tại/mật khẩu xác nhận sai (đếm vào khóa tài khoản) |
| 400 | `INVALID_TWO_FACTOR_CODE` | Mã bật/tắt 2FA sai hoặc hết hạn |
| 400 | `TOTP_SETUP_REQUIRED` | `totp/enable` khi chưa `totp/setup` (hoặc secret tạm không đọc được: setup lại) |
| 401 | `INVALID_TWO_FACTOR_CODE` | `auth/2fa/verify`: mã sai, challenge không tồn tại/hết hạn/đã dùng/quá số lần, hoặc SecurityStamp đã đổi (cùng một phản hồi) |
| 401 | `ACCOUNT_LOCKED_OUT` | Login khi tài khoản đang khóa; `2fa/verify` khi **phương thức 2FA** đang khóa (5 mã sai cộng dồn qua mọi challenge, cả tài khoản Google; 15 phút; đăng nhập/reset mật khẩu không reset) |
| 401 | `INVALID_GOOGLE_TOKEN` | ID token sai chữ ký/audience/hết hạn, hoặc email chưa verify |
| 401 | `ACCOUNT_DISABLED` / `EMAIL_NOT_VERIFIED` | Như login mật khẩu |
| 403 | `ACCOUNT_LOCKED_OUT` | Endpoint `/me/*` cần xác nhận lại khi tài khoản đang khóa mật khẩu; `POST /me/2fa/disable` khi phương thức 2FA đang khóa |
| 409 | `PASSWORD_NOT_SET` | Đổi mật khẩu cho tài khoản chỉ Google (dùng luồng đặt mật khẩu) |
| 409 | `PASSWORD_ALREADY_SET` | Luồng đặt mật khẩu lần đầu khi đã có mật khẩu |
| 400 | `PASSWORD_UNCHANGED` | `PUT /me/password`: mật khẩu hiện tại **đúng** nhưng mật khẩu mới trùng (chỉ xét sau khi kiểm tra khóa và mật khẩu hiện tại nên không là oracle; HTTP 400, không phải 409) |
| 409 | `TWO_FACTOR_ALREADY_ENABLED` | Bật 2FA khi đã có một phương thức đang bật (chỉ một phương thức tại một thời điểm) |
| 409 | `TWO_FACTOR_NOT_ENABLED` / `TWO_FACTOR_NOT_EMAIL` | Tắt khi chưa bật / xin mã email khi phương thức không phải Email |
| 409 | `GOOGLE_ACCOUNT_MISMATCH` | Email đã liên kết với một Google account khác |
| 429 | `RATE_LIMITED` | Vượt giới hạn (`otp` theo IP; `sensitive` theo user) |
| 503 | `GOOGLE_LOGIN_NOT_CONFIGURED` / `GOOGLE_UNAVAILABLE` | Chưa cấu hình client id / không lấy được khóa Google |

**Quy tắc đáng chú ý cho frontend**
- Đổi/đặt mật khẩu, bật/tắt 2FA thay SecurityStamp và thu hồi mọi phiên: response trả `TokenResponse` mới (phiên mới), client phải thay token đang giữ. Access token cũ bị 401 `UNAUTHENTICATED` ngay.
- Google chưa có tài khoản ⇒ tạo Owner không mật khẩu (`hasPassword=false`); email đã Active ⇒ liên kết và gửi mail thông báo; tài khoản còn `PendingVerification` ⇒ xóa mật khẩu/2FA/token của người đăng ký trước, rồi kích hoạt và liên kết.
- `forgot` luôn 204 và không để lộ email có tồn tại; thời gian phản hồi được cân bằng.
- Lỗi 2FA không phân biệt "sai mã" và "challenge hết hạn".
- Logout và thu hồi phiên có hiệu lực **ngay**: access token của phiên đó nhận 401 `UNAUTHENTICATED` từ request kế tiếp (không đợi hết hạn 15 phút). Refresh xoay vòng không làm access token cũ của cùng phiên bị 401.
- Refresh token cấp trước khi có cột stamp (hoặc cấp khi SecurityStamp đã khác) bị từ chối `INVALID_REFRESH_TOKEN`: người dùng phải đăng nhập lại.
- Mã email 2FA: đăng nhập mới trong 60 giây sau lần gửi trước **không** gửi mail mới; mã còn hiệu lực vẫn dùng được.
- Ký tự NUL (`\u0000`) trong bất kỳ trường chuỗi nào ⇒ 400 `VALIDATION_FAILED` (lỗi theo field).
- Google quá thời gian chờ (10 giây) ⇒ 503 `GOOGLE_UNAVAILABLE`.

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
| GET | `/owner/executors/eligible` | Owner | `?vaultId=&search=&page=` → `[{ userId, fullName }]` (không email/phone); chỉ **chuyên gia Executor đã được Admin xác minh** |
| GET | `/owner/handover-cases` | Owner | Các case trên vault của mình (trạng thái, thời gian, không tài liệu) |
| POST | `/owner/step-up/request` | Owner | Gửi OTP step-up cho luồng `halt` → `{ expiresAt }` |
| POST | `/owner/handover-cases/{caseId}/halt` | Owner(own) | "Tôi vẫn còn sống" — cần step-up OTP; khi case **chưa release** (mọi trạng thái trước `In_Progress`, kể cả `Approved`) ⇒ Cancelled |
| GET | `/owner/vaults/{vaultId}/access-log` | Owner(own) | **OWN-5** ai đã xem/tải gì trong kho (Executor, LegalVerifier, Beneficiary, Admin), phân trang, lọc thời gian |
| PUT | `/vaults/{vaultId}/handover-instructions` | Owner(own) | **EXE-2** hướng dẫn bàn giao cho cả kho (mã hóa); hợp đồng chi tiết ở §5 (đã implement đợt 2) |
| PUT | `/vaults/{vaultId}/assets/{assetId}/handover-instructions` | Owner(own) | **EXE-2** hướng dẫn cho từng tài sản; hợp đồng chi tiết ở §6 (đã implement đợt 2) |
| POST | `/vaults/{vaultId}/beneficiary-allocations` | Owner(own) | **OWN-2** chỉ định người thụ hưởng cho cả kho (nhóm tài sản): `{ email, percentage }` → tạo phân bổ cho mọi tài sản Active |

**Rules:** `halt` là cơ chế chống khai tử sai/gian lận; từ `In_Progress` (đã release) chỉ Admin xử lý. Owner **không** có endpoint upload giấy chứng tử.

---

## 5. Vault — `/api/v1/vaults`

**Trách nhiệm:** CRUD vault, chỉ định/thu hồi Executor.
**Phụ thuộc:** Vaults, DigitalAssets, AssetAllocations, ExecutorAssignments, ExecutorSelectionService, Notifications, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/vaults` | Owner | Vault của mình (phân trang, lọc status) |
| POST | `/vaults` | Owner | `{ name, description }` → 201 (Status **Active** ngay, không có Draft); vượt hạn mức gói → 422 `PLAN_VAULT_LIMIT_REACHED` (xem §12b) |
| GET | `/vaults/{vaultId}` | Owner(own) | Chi tiết (kèm `handoverInstructions` đã giải mã, chỉ có ở detail, không có trong list) |
| PUT | `/vaults/{vaultId}/handover-instructions` | Owner(own) | `{ instructions, version }` — đặt/xóa (null hoặc rỗng) hướng dẫn bàn giao ≤ 4000 ký tự, mã hóa; trả vault detail; audit `Vault.InstructionsUpdated` |
| PUT | `/vaults/{vaultId}` | Owner(own) | `{ name, description, version }` |
| DELETE | `/vaults/{vaultId}` | Owner(own) | Soft delete (Closed; asset, allocation, document Active → Revoked) — chỉ khi Active và không có hồ sơ bàn giao mở, ngược lại 409 |
| GET | `/vaults/{vaultId}/readiness` | Owner(own) | Checklist: có asset, mỗi asset phân bổ đủ 100%, beneficiary có tài khoản Active, có executor |
| GET | `/vaults/{vaultId}/executor` | Owner(own) | Assignment hiện tại + lịch sử + `pendingInvitation` / `latestInvitation` (lời mời qua email) |
| PUT | `/vaults/{vaultId}/executor` | Owner(own) | `{ executorUserId }` — nominate **chuyên gia đã xác minh** (Method OwnerNominated, Status Pending); thu hồi lời mời `Pending` nếu có |
| DELETE | `/vaults/{vaultId}/executor` | Owner(own) | Thu hồi; **không** random người thay thế (chỉ thông báo Owner "vault chưa có executor"), luôn thành công kể cả khi không có chuyên gia |
| POST | `/vaults/{vaultId}/executor-invitations` | Owner(own) | `{ email }` → **201** `ExecutorInvitationDto`; rate limit `sensitive` (xem §5b) |
| DELETE | `/vaults/{vaultId}/executor-invitations/{invitationId}` | Owner(own) | **204**; chỉ lời mời `Pending` |

**Business rules**
- Tạo vault tạo luôn dòng proof-of-life của Owner nếu chưa có (mặc định theo runtime policy, `lastConfirmedAt = now`). Nếu đã có dòng nhưng Owner không còn vault nào `Active`/`UnderHandover`/`Released` (đã đóng hết) thì dòng được **khởi động lại** (`Active`, `lastConfirmedAt = now`, đếm trễ về 0, giữ chu kỳ Owner đã chọn). `ProofOfLifeJob` bù dòng cho Owner đã có vault Active nhưng chưa có dòng (bắt đầu từ lúc job chạy; bước chạy cuối cùng của job).
- **Không có bước activate** (đã bỏ 03/12/2026): vault tạo ra là Active. Việc random Executor khi chưa có ai được chọn xảy ra **lúc mở hồ sơ bàn giao** (phần của Executor/handover), không phải lúc tạo vault. `readiness` chỉ là checklist tham khảo.
- Executor nominate phải **eligible** (xem `handover-workflow.md` §4). Executor từ chối hoặc quá `Executor.AcceptSlaDays` không trả lời ⇒ **không random ngay**: Owner được thông báo (in-app + email; vault `Active` không có case mở thì gợi ý mời/chọn người khác, ngược lại báo hệ thống sẽ chỉ định người thay). Random chỉ xảy ra khi mở hồ sơ bàn giao.
- Vault `UnderHandover`/`Released`/`Closed` hoặc có `HandoverRequest` đang mở ⇒ chặn mọi sửa đổi vault/asset/phân bổ (409 `VAULT_NOT_EDITABLE` / `HANDOVER_IN_PROGRESS`). `GET` vault Closed vẫn đọc được.

---

## 5b. Lời mời Executor qua email (đã implement 15/12/2026)

Mọi user thường có thể làm Executor nếu Owner mời qua email; role `Executor` do server thêm khi chấp nhận (vẫn 5 role). Token chỉ có trong link email (`Frontend__InvitationUrl` + `?token=...`), không bao giờ trả qua API.

**Owner** — `/api/v1/vaults/{vaultId}/executor-invitations` (`RequireOwner`, scope theo chủ vault, vault lạ ⇒ 404):

| Method | Path | Mô tả |
| --- | --- | --- |
| POST | `/vaults/{vaultId}/executor-invitations` | Body `{ email }` → **201** `{ id, email, status, createdAt, expiresAt, respondedAt }` (hết hạn sau 7 ngày). Lời mời `Pending` cũ bị thay (`Revoked`, = gửi lại/đổi email). Không tiết lộ email có tài khoản hay không (cùng phản hồi); nếu là user Active còn có thông báo in-app (không token). Rate limit `sensitive` (10/phút/user). Chống spam (đếm từ bảng `INVITATIONS`, trong transaction): cùng Owner + cùng email (chuẩn hóa) trong vòng 60 giây kể từ lời mời gần nhất (mọi vault, mọi trạng thái) ⇒ 409 `INVITATION_COOLDOWN`; email khác (sửa gõ nhầm) không bị chặn; quá 20 lời mời của một Owner trong 24 giờ gần nhất ⇒ 422 `INVITATION_DAILY_LIMIT`. Lỗi: 400 `VALIDATION_FAILED`; 409 `VAULT_CLOSED`/`VAULT_INVALID_STATE` (vault không sửa được hoặc đang có case mở), 409 `EXECUTOR_ALREADY_ASSIGNED` (đã có assignment Pending/Active, phải revoke trước), 409 `INVITATION_COOLDOWN`; 422 `CANNOT_INVITE_SELF`, 422 `INVITATION_DAILY_LIMIT` |
| DELETE | `/vaults/{vaultId}/executor-invitations/{invitationId}` | **204**; chỉ lời mời `Pending` còn hạn, ngược lại 409 `INVITATION_INVALID_STATE`; lời mời của vault khác ⇒ 404 |

`GET /vaults/{id}/executor` thêm `pendingInvitation` (null nếu không có lời mời `Pending` còn hạn) và `latestInvitation` (lời mời gần nhất, để Owner thấy `Declined`/`Expired`/...). `status` của lời mời hiển thị `Expired` khi dòng `Pending` đã quá `expiresAt` (kể cả khi job chưa đánh dấu).

**Người được mời** — `/api/v1/invitations`:

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| POST | `/invitations/lookup` | Ẩn danh, rate limit `auth` (10/phút/IP) | `{ token }` → `{ id, type, ownerName, vaultName, maskedEmail, status, expiresAt }`; token lạ ⇒ 404 `NOT_FOUND` |
| GET | `/invitations` | Đăng nhập, role bất kỳ | Lời mời `Pending` còn hạn gửi tới email (đã chuẩn hóa) của user → `[{ id, type, ownerName, vaultName, status, createdAt, expiresAt }]` |
| POST | `/invitations/{invitationId}/accept` | Đăng nhập | → `{ invitationId, status, vaultId, vaultName, executorAssignmentId }`. Lời mời của email khác ⇒ 404. 409 `INVITATION_INVALID_STATE` (không còn `Pending`), 409 `INVITATION_EXPIRED`, 409 `VAULT_INVALID_STATE`, 409 `EXECUTOR_ALREADY_ASSIGNED`; 422 `EXECUTOR_NOT_ELIGIBLE` (không Active, là Owner/Beneficiary Active của vault, hoặc có role Admin/LegalVerifier). Cùng access token dùng được ngay cho `/executor/*` (role đọc lại từ DB) |
| POST | `/invitations/{invitationId}/decline` | Đăng nhập | → `{ invitationId, status, vaultId, vaultName }`; cùng lỗi 404/409 như accept |

Audit: `Invitation.Created/Revoked/Accepted/Declined/Expired` (không ghi token), accept còn ghi `Executor.Accepted`. `HandoverTimeoutJob` đánh dấu `Expired` và thông báo Owner.

---

## 6. Assets — `/api/v1/vaults/{vaultId}/assets`

**Trách nhiệm:** CRUD tài sản số, dữ liệu bí mật mã hóa, tài liệu đính kèm.
**Phụ thuộc:** DigitalAssets, AssetDocuments, EncryptionKeys, IEncryptionService, IFileStorage, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/vaults/{vaultId}/assets` | Owner(own) | List (không có secret) |
| POST | `/vaults/{vaultId}/assets` | Owner(own) | `{ name, category, description, secret?: { ...fields }, beneficiaries?: [{ email, percentage }] }` → 201; secret mã hóa trước khi lưu; `beneficiaries` tạo phân bổ cùng lúc (tất cả hoặc không gì) |
| GET | `/vaults/{vaultId}/assets/{assetId}` | Owner(own) | Metadata, `hasSecret`, `allocatedPercentage`, `allocations[]` Active (`allocationId, beneficiaryId, beneficiaryName, beneficiaryEmail, percentage, version`), `handoverInstructions` (đã giải mã, chỉ ở detail) |
| PUT | `/vaults/{vaultId}/assets/{assetId}/handover-instructions` | Owner(own) | `{ instructions, version }` như của vault; mã hóa bằng DEK của asset (AAD riêng); trả asset detail; audit `Asset.InstructionsUpdated` |
| PUT | `/vaults/{vaultId}/assets/{assetId}` | Owner(own) | `{ name, category, description, secret?, version }`; `secret` bỏ/null = giữ nguyên, object có trường = thay, object rỗng = xóa |
| DELETE | `/vaults/{vaultId}/assets/{assetId}` | Owner(own) | Soft delete (thu hồi allocations) |
| GET | `/vaults/{vaultId}/assets/{assetId}/secret` | Owner(own) | Giải mã secret `{ secret: {...} }`, **không cần step-up OTP** (user chốt 03/12/2026); audit `Asset.SecretViewed` trong cùng transaction; `Cache-Control: no-store` |
| POST | `/vaults/{vaultId}/assets/{assetId}/documents` | Owner(own) | multipart `file` + `documentType` (Will|OwnershipProof|Other) → 201 metadata `{ id, assetId, fileName, documentType, contentType, sizeBytes, sha256, uploadedAt }`; rate limit `upload` (10/phút/user); audit `AssetDocument.Uploaded` |
| GET | `/vaults/{vaultId}/assets/{assetId}/documents` | Owner(own) | List metadata của document Active (không storageKey), mảng thường không phân trang |
| GET | `/vaults/{vaultId}/assets/{assetId}/documents/{documentId}/content` | Owner(own) | Download (giải mã + kiểm SHA-256); `Content-Disposition: attachment`, `Cache-Control: no-store`, `X-Content-Type-Options: nosniff`; audit `AssetDocument.Downloaded` commit trước khi trả byte |
| DELETE | `/vaults/{vaultId}/assets/{assetId}/documents/{documentId}` | Owner(own) | 204, soft delete (`Status = Revoked`, giữ blob); audit `AssetDocument.Removed` |

**Rules:** asset phải thuộc vault trong route **và** vault thuộc actor (một query duy nhất scope cả hai). `category` ∈ BankAccount, Cryptocurrency, EmailAccount, SocialMedia, CloudStorage, Credential, Document, Other. `name` ≤ 100, `description` ≤ 1000 (văn bản thường, không nhập bí mật). `secret` là object chuỗi: ≤ 20 trường, tên ≤ 50, giá trị ≤ 4000 ký tự. Asset đã Revoked coi như không tồn tại (mọi endpoint trả 404, kể cả secret). File ≤ 10 MB, allowlist PDF/PNG/JPEG/TXT, magic bytes khớp. Mọi thay đổi bị chặn khi vault đang bàn giao.

---

## 7. Beneficiaries

**Trách nhiệm:** Owner chọn người thụ hưởng (đã có tài khoản — Q3) và phân bổ; người thụ hưởng xem tài sản sau khi được cấp quyền.
**Phụ thuộc:** Users, BeneficiaryAssignments, HandoverCases, BeneficiaryReceipts, OtpChallenges, Notifications, IEncryptionService, IFileStorage.

### 7.1 Owner side — `/api/v1/vaults/{vaultId}/beneficiaries`, `/allocations`

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/vaults/{vaultId}/beneficiaries` | Owner(own) | Những người đang có phân bổ Active trong kho (suy ra từ `BENEFICIARY_ASSIGNMENTS`) |
| DELETE | `/vaults/{vaultId}/beneficiaries/{beneficiaryId}` | Owner(own) | Gỡ khỏi kho: mọi phân bổ của người đó trong kho → Revoked |
| GET | `/vaults/{vaultId}/allocations` | Owner(own) | Ma trận asset × beneficiary + tổng % |
| POST | `/vaults/{vaultId}/assets/{assetId}/allocations` | Owner(own) | `{ email, percentage }` → 201 `AllocationDto` — email phải thuộc tài khoản Active (đã xác minh email); server gán thêm role Beneficiary trong cùng transaction |
| PUT | `/vaults/{vaultId}/allocations/{allocationId}` | Owner(own) | `{ percentage, version }` |
| DELETE | `/vaults/{vaultId}/allocations/{allocationId}` | Owner(own) | Status Revoked |

### 7.2 Beneficiary side — `/api/v1/beneficiary`

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/beneficiary/designations` | Beneficiary | Các vault mình được chỉ định (tên Owner, trạng thái chung) — **không** có tài sản |
| POST | `/beneficiary/step-up/request` | Beneficiary | Gửi OTP step-up |
| POST | `/beneficiary/step-up/verify` | Beneficiary | `{ challengeId, code }` → `{ validUntil }` |
| GET | `/beneficiary/inheritances` | Beneficiary(grant) + step-up | Các grant của mình (asset name, category, %, case, status) |
| GET | `/beneficiary/inheritances/{grantId}` | Beneficiary(grant) + step-up | Chi tiết asset + secret giải mã (audit `Beneficiary.AssetViewed`) |
| GET | `/beneficiary/inheritances/{grantId}/documents` | Beneficiary(grant) + step-up | Tài liệu của asset được cấp |
| GET | `/beneficiary/inheritances/{grantId}/documents/{documentId}/content` | Beneficiary(grant) + step-up | Download |
| POST | `/beneficiary/inheritances/{grantId}/receipt` | Beneficiary(grant) | `{ note }` → In_Progress → Received |

**Business rules**
- Không được tự thụ hưởng (BeneficiaryId ≠ OwnerId).
- Tổng % Active mỗi asset ≤ 100 (hai chữ số thập phân); beneficiary và asset cùng vault.
- **Không có grant ⇒ không có dữ liệu tài sản**, bất kể có allocation hay không. Grant = dòng `HANDOVER_CASES` ở `In_Progress`/`Received`, chỉ có sau khi hồ sơ `Approved → In_Progress`; `{grantId}` trong route là `HandoverId`. Thu hồi quyền = `Cancelled`.
- Mọi query bên Beneficiary lọc theo `BENEFICIARY_ASSIGNMENTS.BeneficiaryId = actor` và `HANDOVER_CASES.Status IN (In_Progress, Received)`.
**Đã implement (Owner đợt 1, 03/12/2026):** Vault `GET/POST/GET{id}/PUT/DELETE`, Asset `GET list/POST/GET/PUT/DELETE/GET secret`, `POST .../allocations`. ID là số nguyên (route `{vaultId:int}`), `version` là Guid. Phân trang `page`/`pageSize` → `{ items, page, pageSize, totalCount }`; `GET /vaults?status=` mặc định ẩn vault Closed. Chưa làm: nominate/revoke executor (làm ở module Executor).

**Đã implement (Owner đợt 4, 03/12/2026):** (Phân trang như trên; actor lấy từ JWT.)
- `GET /owner/proof-of-life` → `{ intervalDays, graceDays, lastConfirmedAt, nextDueAt, status }`; chưa có dòng nào ⇒ mặc định 90/30, hai mốc thời gian `null`, status `Active`, không ghi DB. `POST /owner/proof-of-life/confirm` (không body) → cùng shape; 409 `HANDOVER_IN_PROGRESS` nếu một kho của Owner đang có hồ sơ bàn giao mở (dừng hồ sơ là endpoint halt riêng, chưa làm). `PUT /owner/proof-of-life/settings { intervalDays 30-365, graceDays 7-90 }` → cùng shape (400 `VALIDATION_FAILED` nếu ngoài giới hạn); lần lưu đầu tiên khi chưa xác nhận bao giờ được tính là lần xác nhận đầu (tạo dòng, `lastConfirmedAt = now`). Audit `ProofOfLife.Confirmed` / `ProofOfLife.SettingsUpdated`.
- `GET /me/activity?page&pageSize` → `{ items: [{ id, timestamp, action, entityType, entityId, entityName, result, ipAddress }], page, pageSize, totalCount }`, mới nhất trước, chỉ log của chính mình. `entityName` (string, nullable; thêm vào, tương thích ngược) là tên đọc được của entity, resolve theo lô và **chỉ khi entity thuộc chính caller**: `User` → tên (hoặc email), `Vault` → `vaultName`, `Asset` → `assetName`, `AssetDocument` → tên file, `BeneficiaryAssignment` → `"<asset> -> <beneficiary>"`, `ExecutorAssignment` → `"<vault> (<executor>)"`, `HandoverRequest` → `"<caseNumber> (<vault>)"`, `ProofOfLife` → tên, `PaymentTransaction` → `"<paymentMethod> - <planName>"` (vd `VNPay - Premium`; chỉ `paymentMethod` nếu không có plan). Entity của người khác, đã bị xoá, hoặc loại không hỗ trợ ⇒ `null` (không lộ dữ liệu người khác). `/admin/audit-logs` dùng chung logic resolve nhưng không giới hạn theo chủ sở hữu và có thêm `PaymentTransaction` + các entity handover/legal.
- `GET /owner/vaults/{v}/access-log?from&to&page&pageSize` (OWN-5) → items `{ id, timestamp, action, entityType, entityId, result, actorUserId, actorName, entityName }`; `entityName` (string, nullable; thêm vào, tương thích ngược) resolve theo lô bằng cùng logic `/me/activity`, scope theo chủ kho (caller): `Vault`/`Asset`/`AssetDocument`/`BeneficiaryAssignment` thuộc kho của Owner → tên; entity khác chủ, đã xoá hoặc loại không hỗ trợ ⇒ `null`; không trả `details`; gồm log của vault, asset (kể cả Revoked), document, allocation (khớp theo `EntityType` + id cùng loại); không có email/IP của người khác; `from > to` ⇒ 400; chưa gồm log executor/handover (tên entity type chưa chốt).
- `GET /vaults/{v}/executor` → `{ current: {id, executorId, executorName, method, status, assignedAt, respondedAt, endedAt} | null, history: [...] }`.
- `GET /owner/handover-cases` → items `{ id, vaultId, vaultName, requestType, status, initiatedAt, submittedAt, completedAt }` (id = `HandoverRequest`, không có tài liệu).

**Đã implement (Owner đợt 3, 03/12/2026):** `GET /vaults/{v}/allocations` (mọi asset Active kèm allocation Active và `totalPercentage`, asset chưa phân bổ có total 0; kho Closed trả rỗng), `PUT /vaults/{v}/allocations/{id}` (`{percentage, version}` → `AllocationDto`), `DELETE` (204, Revoked, giữ role Beneficiary), `POST /vaults/{v}/beneficiary-allocations` (`{email, percentage}` → 201, mảng `{assetId, assetName, allocation}`; tất cả-hoặc-không; 422 `VAULT_HAS_NO_ASSETS`, 422 `ALLOCATION_EXCEEDS_100` nêu tên asset, 409 `DUPLICATE_BENEFICIARY`). Chưa làm: `GET/DELETE /vaults/{v}/beneficiaries`.

| HTTP | `code` | Khi nào |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | Sai độ dài/category/secret/percentage (>0, ≤100, tối đa 2 số lẻ), email trùng trong cùng request |
| 404 | `NOT_FOUND` | Vault/asset không tồn tại, không thuộc Owner, asset không thuộc vault trong route, hoặc asset đã Revoked |
| 409 | `VAULT_NOT_EDITABLE` | Vault Closed/UnderHandover/Released |
| 409 | `HANDOVER_IN_PROGRESS` | Vault có `HandoverRequest` đang mở |
| 409 | `CONCURRENCY_CONFLICT` | `version` cũ, hoặc hai request đồng thời sửa cùng vault/asset |
| 409 | `DUPLICATE_BENEFICIARY` | Người đó đã có phân bổ Active cho asset |
| 422 | `BENEFICIARY_NOT_ELIGIBLE` | Email không có tài khoản Active, hoặc người đó là Executor đang chờ/đang hoạt động của vault (cùng một thông báo) |
| 422 | `CANNOT_ALLOCATE_TO_SELF` | Owner phân bổ cho chính mình |
| 422 | `ALLOCATION_EXCEEDS_100` | Tổng phân bổ Active của asset > 100% |

Serialize phân bổ đồng thời: mỗi lần thêm phân bổ làm đổi `ConcurrencyStamp` của asset, request thứ hai thua ⇒ 409.

**Đã implement (Owner đợt 2, 03/12/2026):** 4 endpoint document + `PUT` handover-instructions của vault và asset (xem bảng §5, §6). Quy tắc document: tối đa **20 document Active/asset** (422 `DOCUMENT_LIMIT_REACHED`); file ≤ 10 MB (413 `PAYLOAD_TOO_LARGE`, request body giới hạn ~10,25 MB), không rỗng (400); allowlist PDF/PNG/JPEG/TXT kiểm bằng **đuôi file + magic bytes** (TXT: UTF-8 hợp lệ, không có NUL), sai → 415 `UNSUPPORTED_FILE_TYPE`; `contentType` do server quyết định (bỏ qua Content-Type client); tên file được làm sạch (bỏ đường dẫn, ký tự điều khiển, ≤ 255). SHA-256 của bản gốc lưu và kiểm khi tải. File mã hóa AES-256-GCM bằng DEK của asset (AAD gắn asset + key version + storage key), lưu ở bảng `STORED_FILES` qua `IFileStorage`; `AssetDocument.StoragePath` là khóa ngẫu nhiên, không bao giờ trả ra API. Xóa vault/asset ⇒ document Active → Revoked. Instructions: `{ instructions, version }`, null/rỗng = xóa, ≤ 4000 ký tự, version sai → 409 `CONCURRENCY_CONFLICT`; vault dùng `IEncryptionService` (purpose `vault-instructions:{vaultId}`), asset dùng DEK (AAD `...|instructions`). Mã audit: `AssetDocument.Uploaded/Downloaded/Removed`, `Vault.InstructionsUpdated`, `Asset.InstructionsUpdated`. DEK của asset được tạo ngay khi tạo asset (một lần trong transaction), nên các lần upload song song đầu tiên không còn tranh nhau tạo DEK; asset cũ chưa có DEK vẫn được tạo DEK ở lần dùng đầu, hai request đồng thời lúc đó vẫn có thể nhận 409 `DUPLICATE_DATA`. **Hạn mức dung lượng:** tổng `SizeBytes` của mọi document do Owner tải lên (kể cả đã Revoked, vì blob được giữ) cộng file mới không vượt `MaxStorageBytes` của gói hiện tại (Free 50 MB, Premium 2 GB; xem §12b); vượt ⇒ 422 `PLAN_STORAGE_LIMIT_REACHED` (thay `STORAGE_QUOTA_EXCEEDED` cũ; race nhỏ được chấp nhận). Phân bổ: mỗi phân bổ tạo ra ghi một audit `Allocation.Created` (EntityType `BeneficiaryAssignment`, EntityId = assignment id), cả khi tạo asset kèm beneficiaries, thêm một phân bổ, hoặc phân bổ cả vault. `page` tối đa 100000, `pageSize` 1–100 (ngoài khoảng ⇒ 400).

**Đã implement (04/12/2026) — Beneficiary side, Owner `/beneficiaries`, readiness, dashboard, notifications:**
- `GET /beneficiary/designations` → mảng `{ vaultId, vaultName, ownerName, status }` (status = trạng thái vault; chỉ vault có phân bổ Active của mình, không asset, không cần step-up).
- Giới hạn đã chấp nhận: phiên step-up gắn theo user (không theo phiên đăng nhập), hiệu lực 15 phút; logout/đổi mật khẩu không xóa phiên step-up. Rate limit: `GET /beneficiary/inheritances/{grantId}` và download tài liệu dùng policy `inheritance` (30 req/phút/user, `RateLimiting:Inheritance`); `step-up/verify` dùng `sensitive`.
- `POST /beneficiary/step-up/request` (rate limit `otp`) → `{ challengeId, expiresAt }`, gửi OTP 6 số qua email; trong 60 giây cooldown trả lại challenge còn hạn (không gửi mail mới). **Khác hợp đồng cũ:** response có `challengeId` để khớp với `verify`. `POST /beneficiary/step-up/verify { challengeId, code }` (rate limit `sensitive`) → `{ validUntil }`; sai mã/hết hạn/challenge không phải mới nhất ⇒ 400 `INVALID_OTP` (tối đa 5 lần/challenge). "Phiên step-up" = dòng audit `Beneficiary.StepUpVerified` thành công mới nhất của user, hiệu lực `Otp:StepUpValidMinutes` (mặc định 15) kể từ lúc verify; không thêm bảng (không migration). Chưa có/hết hiệu lực step-up ⇒ **403 `STEP_UP_REQUIRED`** trên 4 endpoint `inheritances`.
- `GET /beneficiary/inheritances?page&pageSize` → `{ items: [{ grantId, assetId, assetName, category, percentage, vaultId, vaultName, caseId, caseNumber, status, grantedAt, receivedAt }], page, pageSize, totalCount }`; `grantId` = `HandoverId` (cùng nghĩa với `POST .../receipt`); chỉ grant In_Progress/Received của chính mình.
- `GET /beneficiary/inheritances/{grantId}` → thêm `description`, `secret` (đã giải mã), `assetHandoverInstructions`, `vaultHandoverInstructions` (đã giải mã); `Cache-Control: no-store`; audit `Beneficiary.AssetViewed` (EntityType `Asset`, nên Owner thấy trong access-log), set `FirstAccessedAt` lần đầu. `GET .../documents` → mảng `DocumentDto`; `GET .../documents/{documentId}/content` → file (giải mã + kiểm SHA-256, audit `Beneficiary.DocumentDownloaded` commit trước khi trả byte). Không có grant / grant của người khác / document không thuộc asset được cấp ⇒ 404.
- `GET /notifications?isRead&page&pageSize` → phân trang `{ id, type, title, message, relatedEntityType, relatedEntityId, isRead, createdAt }` (mới nhất trước); `GET /notifications/unread-count` → `{ count }`; `POST /notifications/{id}/read` → 204 (của người khác ⇒ 404); `POST /notifications/read-all` → 204.
- `GET /owner/dashboard` → `{ vaultCount, assetCount, allocation: { fully, partially, unallocated }, beneficiaryCount, executor: { vaultsWithExecutor, vaultsWithoutExecutor }, openHandoverCases, proofOfLife }` (không tính vault Closed).
- `GET /vaults/{v}/readiness` → `{ vaultId, isReady, items: [{ code, passed, message }] }`, code ∈ `HAS_ASSETS`, `ASSETS_FULLY_ALLOCATED`, `BENEFICIARIES_ACTIVE`, `HAS_EXECUTOR` (Pending/Active); chỉ tham khảo, không chặn gì.
- `GET /vaults/{v}/beneficiaries` → mảng `{ beneficiaryId, fullName, email, assetCount, totalPercentage }`. `DELETE /vaults/{v}/beneficiaries/{beneficiaryId}` → 204: Revoked mọi allocation Active của người đó trong kho (giữ role Beneficiary); cùng quy tắc 409 `VAULT_NOT_EDITABLE`/`HANDOVER_IN_PROGRESS` như thu hồi một allocation; người không có allocation Active ⇒ 404; audit `Allocation.Revoked` từng dòng + `Beneficiary.Removed` (EntityType `Vault`).

- **Đã chốt (02/12/2026):** không có bước thêm người thụ hưởng riêng và không có bảng người thụ hưởng theo kho. Owner chọn người bằng email ngay khi phân bổ; `{beneficiaryId}` trong route là `UserId`.

---

## 8. Executor — `/api/v1/executor`

**Trách nhiệm:** nhận/từ chối phân công, mở case (báo tử), tiếp nhận case, nộp giấy chứng tử & bằng chứng, gửi thẩm định, hoàn tất.
**Phụ thuộc:** ExecutorAssignments, HandoverCases, HandoverDocuments, LegalReviews, LegalVerifierAssignmentService, HandoverStateMachine, IFileStorage, Notifications, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/executor/assignments` | Executor | Assignment của mình (vault name, owner name, status) |
| POST | `/executor/assignments/{assignmentId}/accept` | Executor(assigned) | Pending → Active |
| POST | `/executor/assignments/{assignmentId}/decline` | Executor(assigned) | `{ reason }` → Declined; notify Owner |
| POST | `/executor/assignments/{assignmentId}/handover-cases` | Executor(assigned, Active) | Báo tử ⇒ mở case (`RequestType=ExecutorReport`, Status Draft) |
| GET | `/executor/cases` | Executor | Case của mình (lọc status) |
| GET | `/executor/cases/{caseId}` | Executor(assigned) | Chi tiết: vault, owner, danh sách asset & beneficiary (không secret), timeline |
| POST | `/executor/cases/{caseId}/accept` | Executor(assigned) | Case do hệ thống mở: Pending_Executor → Draft |
| POST | `/executor/cases/{caseId}/decline` | Executor(assigned) | `{ reason }` ⇒ assignment Declined, hệ thống random người thay thế (trong case) |
| POST | `/executor/cases/{caseId}/death-certificate` | Executor(assigned) | multipart `file` → DocumentType DeathCertificate (bản cũ ⇒ Superseded) |
| POST | `/executor/cases/{caseId}/documents` | Executor(assigned) | multipart `file`, `documentType` (SupportingEvidence/AdditionalInformation) |
| GET | `/executor/cases/{caseId}/documents` | Executor(assigned) | Metadata |
| GET | `/executor/cases/{caseId}/documents/{documentId}/content` | Executor(assigned) | Download |
| POST | `/executor/cases/{caseId}/submit` | Executor(assigned) | `{ note }` ⇒ Pending_Legal; hệ thống phân công LegalVerifier. Cần ≥1 tài liệu Active (DeathCertificate/SupportingEvidence/AdditionalInformation), thiếu ⇒ 422 `EVIDENCE_REQUIRED` |
| POST | `/executor/cases/{caseId}/complete` | Executor(assigned) | `{ note? }` (tối đa 1000); In_Progress → Completed, Vault → Closed. Thủ công: Beneficiary xác nhận nhận **không** tự đóng vault; sai trạng thái ⇒ 409 `HANDOVER_INVALID_STATE` |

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
**Phụ thuộc:** HandoverCases (gồm cấp quyền), HandoverDocuments, LegalReviews, HandoverStateMachine, Notifications, AuditLog.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/legal/cases` | LegalVerifier | Case được giao (lọc status) |
| GET | `/legal/cases/{caseId}` | LegalVerifier(assigned) | Vault, owner, executor, danh sách asset/allocation (không secret), các vòng review |
| GET | `/legal/cases/{caseId}/documents` | LegalVerifier(assigned) | Metadata bằng chứng |
| GET | `/legal/cases/{caseId}/documents/{documentId}/content` | LegalVerifier(assigned) | Download |
| POST | `/legal/cases/{caseId}/approve` | LegalVerifier(assigned) | `{ comment }` ⇒ **ký xác nhận điện tử (LEG-3)** bằng khóa của verifier, lưu `DIGITAL_SIGNATURES` ⇒ Approved → (tự động) In_Progress, tạo grants |
| POST | `/legal/cases/{caseId}/documents/{documentId}/verify-signature` | LegalVerifier(assigned) | **LEG-2** xác thực chữ ký số của tài liệu qua `ISignatureService` (mock) → `{ valid, signer, algorithm }` |
| GET | `/legal/history` | LegalVerifier | **LEG-4** các hồ sơ đã quyết định, trạng thái pháp lý |
| POST | `/legal/cases/{caseId}/reject` | LegalVerifier(assigned) | `{ comment }` bắt buộc ⇒ Rejected |
| POST | `/legal/cases/{caseId}/request-info` | LegalVerifier(assigned) | `{ comment }` bắt buộc ⇒ Additional_Info |

**Rules:** chỉ quyết định khi case `Pending_Legal` và verifier là người được giao của vòng hiện tại; approve yêu cầu có ít nhất một tài liệu Active loại `DeathCertificate`/`SupportingEvidence`/`AdditionalInformation`, nếu không 422 `EVIDENCE_REQUIRED` (giống submit của Executor). Verifier không được là Owner/Beneficiary/Executor của vault.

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
| GET | `/admin/audit-logs`, `/admin/audit-logs/{logId}` | Audit log toàn hệ thống; mỗi dòng có `entityName` (nếu resolve được) và `details` (string?, ví dụ lý do + tham số của thao tác Admin billing; **không** có trong `/me/activity`) |
| * | `/admin/subscription-plans`, `/admin/payments`, `/admin/subscriptions`, `/admin/integrations/vnpay` | Quản trị gói/thanh toán/subscription/VNPay — xem [admin-billing-api.md](admin-billing-api.md) |

**Quyền:** tất cả `Admin`. **Rules:** Admin **không** xem secret asset hay nội dung file của Owner; mọi hành động Admin audit với `reason` bắt buộc khi can thiệp case. Không có role Staff để gán.

---

## 12b. Gói dịch vụ & thanh toán VNPay — `/api/v1` (đã implement 08/12/2026)

**Trách nhiệm:** gói Free/Premium, hạn mức theo gói, thanh toán Premium qua VNPay (sandbox). Chỉ **Owner** mua gói và xem gói của mình.
**Phụ thuộc:** `SUBSCRIPTION_PLANS`, `USER_SUBSCRIPTIONS`, `PAYMENT_TRANSACTIONS`, `AuditLogs`.

| Method | Path | Quyền | Mô tả |
| --- | --- | --- | --- |
| GET | `/subscription-plans` | Auth (mọi role) | Danh sách gói đang bán: `[{ id, name, maxVaults, maxStorageBytes, price, durationDays }]` (`durationDays` 0 = không hết hạn, gói Free) |
| GET | `/me/subscription` | Owner | Gói hiện tại `{ planId, planName, isFree, maxVaults, maxStorageBytes, startDate, endDate, usage: { vaultCount, storageUsedBytes } }`; `startDate/endDate` = `null` với Free |
| POST | `/payments/vnpay` | Owner | `{ planId }` → `{ transactionId, paymentUrl, amount, expiresAt }`. FE redirect trình duyệt tới `paymentUrl`. Rate limit `sensitive` |
| GET | `/payments/vnpay/ipn` | **Anonymous** (chữ ký là xác thực) | VNPay gọi server-to-server. Luôn HTTP 200, body đúng `{"RspCode":"..","Message":".."}` (không phải ProblemDetails) |
| GET | `/payments/vnpay/return` | Owner | FE chuyển nguyên query string VNPay → BE xác minh + chốt giao dịch → `{ transactionId, status, planName, amount, paidAt, responseCode, message }` |
| GET | `/payments` | Owner | Lịch sử thanh toán của chính mình (mới nhất trước, phân trang `page/pageSize`): `{ transactionId, planName, amount, paymentMethod, status, transactionCode, createdAt, paidAt }` |

**Luồng:** FE gọi `POST /payments/vnpay` → redirect `paymentUrl` → VNPay đưa trình duyệt về `VnPay:ReturnUrl` (trang của **FE**, mặc định `http://localhost:50808/payment/vnpay-return`) → FE gọi `GET /payments/vnpay/return?<nguyên query>` kèm JWT. VNPay cũng gọi IPN trực tiếp tới BE. IPN và return dùng **chung một đường chốt giao dịch, idempotent** (Pending → Success/Failed đúng một lần, trong một transaction cùng audit), nên khi dev/demo IPN không tới được localhost thì return vẫn kích hoạt gói. `status` ∈ `Pending | Success | Failed`.

**Gói hiện tại** = `UserSubscription` Active mới nhất có `EndDate > now` (giờ từ `IClock`, đánh giá lúc đọc, không có job); không có thì Free. Mua Premium khi Premium còn hạn → `EndDate` cộng thêm `durationDays` từ `EndDate` hiện tại; ngược lại bắt đầu từ lúc thanh toán. Gói Free (giá 0) hoặc không active không mua được.

**Hạn mức:** Free = 1 vault, 50 MB tài liệu; Premium = 10 vault, 2 GB, 99.000 VND / 30 ngày (seed bằng migration `AddVnPaySubscriptions`). Vault đã xóa (Closed) không tính. Dữ liệu hiện có vượt hạn mức không bị xóa/ẩn, chỉ chặn tạo mới. Storage = tổng `SizeBytes` mọi document do Owner tải lên (kể cả đã Revoked, vì blob được giữ). Kiểm trong transaction của use case; race giữa hai request song song được chấp nhận. **Thay thế** hạn mức cố định 100 MB cũ (`STORAGE_QUOTA_EXCEEDED`).

**IPN contract (`vnp_*` query):** xác minh `vnp_SecureHash` (HMAC-SHA512, sort key ordinal, `key=WebUtility.UrlEncode(value)` nối `&`, bỏ `vnp_SecureHash`/`vnp_SecureHashType`, so sánh constant-time) rồi:

| RspCode | Message | Khi |
| --- | --- | --- |
| `00` | `Confirm Success` | Giao dịch Pending được chốt (Success nếu `vnp_ResponseCode=00` và `vnp_TransactionStatus=00`, ngược lại Failed) |
| `01` | `Order not found` | `vnp_TxnRef` không có |
| `02` | `Order already confirmed` | Giao dịch đã Success/Failed (gọi lại an toàn) |
| `04` | `Invalid amount` | `vnp_Amount/100` ≠ `Amount` |
| `97` | `Invalid signature` | Sai chữ ký (hoặc chưa cấu hình VNPay) |
| `99` | `Unknown error` | Lỗi không mong đợi (VNPay sẽ gọi lại) |

**Mã lỗi mới:** `422 PLAN_VAULT_LIMIT_REACHED` (`POST /vaults`), `422 PLAN_STORAGE_LIMIT_REACHED` (upload document), `422 PLAN_NOT_PURCHASABLE` (gói Free/không active), `404 NOT_FOUND` (plan không tồn tại; giao dịch của Owner khác ở `return`), `400 INVALID_PAYMENT_SIGNATURE` / `INVALID_PAYMENT_AMOUNT` (`return`), `503 PAYMENT_NOT_CONFIGURED` (thiếu `VnPay:TmnCode`/`HashSecret`; phần còn lại của app vẫn chạy). Audit: `Payment.Created`, `Payment.Succeeded`, `Payment.Failed`.

**Cấu hình** (section `VnPay`; `TmnCode`, `HashSecret` là secret — user-secrets/biến môi trường `VnPay__TmnCode`, `VnPay__HashSecret`): `BaseUrl` (mặc định sandbox `https://sandbox.vnpayment.vn/paymentv2/vpcpay.html`), `ReturnUrl` (mặc định `http://localhost:50808/payment/vnpay-return`), `Version` `2.1.0`, `PaymentTimeoutMinutes` 15. `vnp_CreateDate/ExpireDate` theo giờ Việt Nam (UTC+7, tính từ `IClock`). `HashSecret` và URL đã ký không bao giờ được log.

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

`Auth.Registered`, `Auth.LoginSucceeded`, `Auth.LoginFailed`, `Auth.LockedOut`, `Auth.RefreshTokenReuseDetected`, `Auth.PasswordChanged`, `Auth.TwoFactorChanged`, `Vault.Created/Updated/Deleted`, `Asset.Created/Updated/Deleted/SecretViewed`, `Vault.InstructionsUpdated`, `Asset.InstructionsUpdated`, `Allocation.Created/Updated/Revoked`, `AssetDocument.Uploaded/Removed/Downloaded`, `Beneficiary.Removed`, `ProofOfLife.SettingsUpdated`, `Executor.Nominated/RandomAssigned/Accepted/Declined/Revoked/Reassigned`, `Invitation.Created/Revoked/Accepted/Declined/Expired`, `ProofOfLife.Confirmed/Warning/Triggered`, `Handover.Opened/Accepted/Halted/Cancelled`, `Handover.DeathCertificateUploaded`, `Handover.DocumentUploaded`, `Handover.Submitted`, `Legal.VerifierAssigned/Approved/Rejected/InfoRequested`, `Handover.Released/Completed`, `Beneficiary.AssetViewed/DocumentDownloaded/ReceiptConfirmed`, `Admin.UserCreated/RolesChanged/UserLocked/SettingChanged/CaseReassigned/CaseCancelled`.
