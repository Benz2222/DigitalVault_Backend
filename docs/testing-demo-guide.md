# Hướng dẫn test và demo — DigitalVault Backend

Tài liệu này giúp cả nhóm chạy thử backend và demo trọn luồng bàn giao tài sản số. Luồng đã chạy thông trên server thật ngày 04/12/2026.

## 1. Địa chỉ

| Môi trường | Địa chỉ |
|---|---|
| Server (Render) | `https://digitalvault-api-latest-1.onrender.com` |
| Swagger | `https://digitalvault-api-latest-1.onrender.com/swagger` |
| API | prefix `/api/v1` |
| Local | `http://localhost:5044` (Swagger ở `/swagger`) |

Server Render gói miễn phí sẽ ngủ khi không có ai gọi. Request đầu tiên có thể mất 30–60 giây, nên mở Swagger trước khi demo vài phút.

## 2. Tài khoản test

Mọi tài khoản test dùng **email thật** theo dạng bí danh của Gmail: `<gmail>+<vai>@gmail.com`. Gmail bỏ qua phần sau dấu `+`, nên tất cả thư đều về một hộp thư `<gmail>@gmail.com` mà vẫn là các tài khoản khác nhau.

| Role | Email | Ghi chú |
|---|---|---|
| Owner | `<gmail>+owner@gmail.com` | Tự đăng ký bằng `POST /auth/register` |
| Beneficiary | `<gmail>+beneficiary@gmail.com` | Tự đăng ký; role Beneficiary được thêm khi được phân bổ tài sản |
| Executor | `<gmail>+executor1@gmail.com`, `<gmail>+executor2@gmail.com` | Admin tạo bằng `POST /admin/users` |
| LegalVerifier | `<gmail>+verifier1@gmail.com`, `<gmail>+verifier2@gmail.com` | Admin tạo bằng `POST /admin/users` |

- **Gmail gốc và mật khẩu không ghi ở đây** (repo công khai). Hỏi Dũng.
- **Không dùng email giả** (`@digitalvault.dev`, `@example.com`, email bịa) trên server. Thư gửi tới địa chỉ không tồn tại bị trả lại; nhà cung cấp email coi đó là spam và khóa tài khoản gửi thư (Brevo đã khóa vĩnh viễn vì lý do này). Các tài khoản `@digitalvault.dev` cũ trên server đã được đổi sang email `+alias` ngày 09/12/2026 (mật khẩu giữ nguyên). Cần đổi email tài khoản khác thì Admin gọi `PUT /admin/users/{userId}`.
- Mail gửi tới email trường/công ty (ví dụ `@fpt.edu.vn`) có thể bị chặn hoặc vào Junk vì hệ thống gửi từ một địa chỉ Gmail qua Mailjet. Demo nên dùng Gmail; nhớ xem cả thư mục Spam.
- **Người thụ hưởng bắt buộc có email thật**, vì phải nhập OTP mới xem được tài sản.
- Tài khoản mới đăng ký luôn là Owner, và phải xác nhận mã gửi về email trước khi đăng nhập.

## 3. Đăng nhập trên Swagger

1. Gọi `POST /api/v1/auth/login` với `{ "email": "...", "password": "..." }`.
2. Copy `accessToken` trong phản hồi.
3. Bấm **Authorize** (góc trên phải), dán token (không cần chữ `Bearer`), rồi bấm Authorize.
4. Token sống ngắn. Gặp 401 `UNAUTHENTICATED` thì đăng nhập lại, hoặc gọi `POST /auth/refresh`.

Mỗi role cần đăng nhập riêng. Khi đổi vai, bấm Authorize → Logout rồi dán token của người khác. Demo bằng nhiều cửa sổ ẩn danh sẽ đỡ rối hơn.

## 4. Kịch bản demo trọn luồng

Ghi lại các ID trả về (`vaultId`, `assetId`, `assignmentId`, `caseId`, `grantId`) để dùng cho bước sau.

**Giới hạn gói:** Owner chưa mua gói là gói **Free**: tối đa **1 kho** chưa đóng và **50 MB** tài liệu. Owner đã có 1 kho thì `POST /vaults` trả 422 `PLAN_VAULT_LIMIT_REACHED`. Xem gói và mức đã dùng bằng `GET /me/subscription`. Muốn tạo thêm kho thì mua Premium (mục 4b) hoặc dùng một Owner mới.

### Bước 1 — Owner chuẩn bị kho

| # | API | Body / ghi chú | Kết quả mong đợi |
|---|---|---|---|
| 1 | `POST /vaults` | `{ "name": "Kho demo", "description": "..." }` | 201, lấy `id` → `vaultId` |
| 2 | `POST /vaults/{vaultId}/assets` | xem ví dụ bên dưới | 201, lấy `id` → `assetId` |
| 3 | `POST /vaults/{vaultId}/assets/{assetId}/documents` | form: `file` (PDF/PNG/JPEG/TXT ≤ 10 MB), `documentType` = `Will` / `OwnershipProof` / `Other` | 201 |
| 4 | `GET /vaults/{vaultId}/readiness` | | `isReady: true` khi có tài sản, phân bổ đủ 100%, có executor |
| 5 | `GET /owner/executors/eligible` | danh sách executor đủ điều kiện | 200 |
| 6 | `PUT /vaults/{vaultId}/executor` | `{ "executorUserId": <id> }` | 200, trạng thái `Pending` |
| 7 | `GET /owner/dashboard` | | số kho, tài sản, phân bổ, executor |

Ví dụ tạo tài sản, chọn luôn người thụ hưởng:

```json
{
  "name": "Ví BTC",
  "category": "Cryptocurrency",
  "description": "Không ghi bí mật ở đây",
  "secret": { "seed": "abandon test phrase" },
  "beneficiaries": [ { "email": "<email người thụ hưởng>", "percentage": 100 } ]
}
```

- `category`: `BankAccount`, `Cryptocurrency`, `EmailAccount`, `SocialMedia`, `CloudStorage`, `Credential`, `Document`, `Other`.
- Bí mật chỉ đặt trong `secret`, vì phần này được mã hóa. `name` và `description` lưu dạng văn bản thường.
- Email người thụ hưởng phải là tài khoản đã kích hoạt, không được là chính Owner. Tổng phân bổ của mỗi tài sản không quá 100%.

### Bước 2 — Executor nhận việc và mở hồ sơ

| # | API | Kết quả mong đợi |
|---|---|---|
| 1 | `GET /executor/assignments` | thấy kho vừa được chỉ định, `Pending` |
| 2 | `POST /executor/assignments/{assignmentId}/accept` | 200 |
| 3 | `POST /executor/assignments/{assignmentId}/handover-cases` | 201, lấy `caseId`, hồ sơ `Draft` |
| 4 | `POST /executor/cases/{caseId}/death-certificate` | form `file` (PDF/ảnh) → 201 |
| 5 | `POST /executor/cases/{caseId}/submit` | `{ "note": "..." }` → hồ sơ `Pending_Legal` |

Khi gửi thẩm định, hệ thống tự giao hồ sơ cho một LegalVerifier.

### Bước 3 — LegalVerifier thẩm định

Đăng nhập lần lượt các verifier, gọi `GET /legal/cases` xem ai được giao hồ sơ.

| # | API | Kết quả mong đợi |
|---|---|---|
| 1 | `GET /legal/cases` | thấy hồ sơ, lấy `version` |
| 2 | `GET /legal/cases/{caseId}/documents` | thấy giấy chứng tử |
| 3 | `POST /legal/cases/{caseId}/approve` | `{ "comment": "Hợp lệ", "version": "<version>" }` → hồ sơ `In_Progress`, kho `Released` |

Có thể demo thêm `reject` hoặc `request-info` (cùng body, `comment` bắt buộc) trên một hồ sơ khác.

### Bước 4 — Người thụ hưởng nhận tài sản

| # | API | Kết quả mong đợi |
|---|---|---|
| 1 | `GET /beneficiary/designations` | thấy kho mình được chỉ định (không có chi tiết tài sản) |
| 2 | `GET /beneficiary/inheritances` | **403 `STEP_UP_REQUIRED`**, vì chưa xác thực OTP (đây là điểm demo bảo mật) |
| 3 | `POST /beneficiary/step-up/request` | trả `challengeId`, mã 6 số gửi về email (hiệu lực 5 phút) |
| 4 | `POST /beneficiary/step-up/verify` | `{ "challengeId": "<id>", "code": "<mã>" }` → `validUntil` (15 phút) |
| 5 | `GET /beneficiary/inheritances` | danh sách tài sản được nhận, lấy `grantId` |
| 6 | `GET /beneficiary/inheritances/{grantId}` | chi tiết kèm **bí mật đã giải mã** |
| 7 | `GET /beneficiary/inheritances/{grantId}/documents` rồi `.../documents/{documentId}/content` | tải đúng file Owner đã tải lên |
| 8 | `POST /beneficiary/inheritances/{grantId}/receipt` | `{ "note": "Đã nhận" }` → khi mọi người thụ hưởng đã nhận, hồ sơ **tự chuyển `Completed`** và kho `Closed` |

### Bước 5 — Kiểm tra lại

- Owner: `GET /owner/vaults/{vaultId}/access-log` thấy `Beneficiary.AssetViewed`, `Beneficiary.DocumentDownloaded`, `Vault.Closed`.
- Owner: `GET /owner/handover-cases` thấy hồ sơ `Completed`.
- Mọi người: `GET /notifications` và `GET /notifications/unread-count` thấy thông báo từng bước.
- `GET /handover-cases/{caseId}/timeline` (Executor) thấy dòng thời gian hồ sơ.

## 4b. Mua gói Premium bằng VNPay (sandbox)

Chỉ Owner mua được. Đây là môi trường thử của VNPay, không trừ tiền thật.

| # | API / thao tác | Kết quả mong đợi |
|---|---|---|
| 1 | `GET /subscription-plans` | `Free` (1 kho, 50 MB) và `Premium` (10 kho, 2 GB, 99.000đ / 30 ngày) |
| 2 | `POST /payments/vnpay` với `{ "planId": 2 }` | trả `paymentUrl`, link sống 15 phút |
| 3 | Mở `paymentUrl` trên trình duyệt → **Thẻ nội địa** → ngân hàng **NCB** | thẻ `9704198526191432198`, tên `NGUYEN VAN A`, ngày phát hành `07/15`, OTP `123456` |
| 4 | VNPay chuyển về trang `/payment/vnpay-return` của FE | FE gọi `GET /payments/vnpay/return?<nguyên query>` → `status: "Success"` |
| 5 | `GET /me/subscription` | gói `Premium`, có `endDate` |
| 6 | `GET /payments` | lịch sử giao dịch |

- Không cần trang của FE gói vẫn được kích hoạt: VNPay tự gọi IPN về server (`/api/v1/payments/vnpay/ipn`).
- Link không thanh toán thì giao dịch ở trạng thái `Pending` mãi, không sao.
- VNPay báo lỗi code 72 ("Không tìm thấy website") hoặc 70 (sai chữ ký): kiểm tra `VnPay__TmnCode` / `VnPay__HashSecret` trên Render, thường do dán thừa dấu xuống dòng.

## 5. Các điểm demo bảo mật

| Thử | Kết quả mong đợi |
|---|---|
| Owner B gọi `GET /vaults/{vaultId}` của Owner A | 404 (không lộ là kho tồn tại) |
| Người thụ hưởng xem tài sản khi chưa nhập OTP | 403 `STEP_UP_REQUIRED` |
| Người thụ hưởng khác xem `grantId` không phải của mình | 404 |
| Sai OTP 5 lần | bị khóa, nhập đúng cũng trả 400 `INVALID_OTP` |
| Sai mật khẩu 5 lần khi đăng nhập | 401 `ACCOUNT_LOCKED_OUT` trong 15 phút |
| Gọi API quá nhanh | 429 `RATE_LIMITED` |
| Tải lên file `.exe` đổi đuôi thành `.pdf` | 415 `UNSUPPORTED_FILE_TYPE` (server kiểm nội dung file) |
| Sửa kho khi đang có hồ sơ bàn giao | 409 `HANDOVER_IN_PROGRESS` |

## 6. Lưu ý thường gặp

- **Executor bấm `complete` sau khi người thụ hưởng đã xác nhận → 409 `HANDOVER_INVALID_STATE`.** Đây là hành vi đúng, vì hồ sơ đã tự `Completed`. FE nên ẩn nút khi hồ sơ đã `Completed`.
- Mỗi kho chỉ chạy được **một lần bàn giao**. Xong thì kho `Closed`, muốn demo lại phải tạo kho mới.
- Kho có hồ sơ đang mở thì **không sửa được** tài sản/phân bổ (409). Chuẩn bị đủ dữ liệu trước khi Executor mở hồ sơ.
- Lỗi luôn có dạng `{ status, title, detail, code, traceId, errors? }`. Xử lý theo `code`. Danh sách `code` theo từng API có trong Swagger.
- Mật khẩu mới: 12–128 ký tự, có ít nhất 1 chữ cái và 1 chữ số.
- **Không** dùng `SeedDevData` hay chạy API local trỏ vào Supabase (API đã có guard: host DB không phải local thì tự bỏ qua migrate/seed lúc khởi động và ghi warning; seed không có cách ép, migrate chỉ khi `Database:AllowRemoteStartupMigration=true`). Dữ liệu mã hóa tạo từ máy local, server không đọc được (khóa khác nhau). Chạy migration lên Supabase thì dùng `dotnet-ef database update`, không chạy API.
- Code mới có migration thì **chạy migration lên Supabase trước** rồi mới deploy Render, nếu không các API đọc cột mới trả 500.
- Email gửi qua **Mailjet** (`in-v3.mailjet.com`, cổng 2525; Render free chặn 25/465/587). Mailjet free: 200 thư/ngày, 6.000 thư/tháng. Không bấm gửi mã liên tục.
- Khi dán biến môi trường trên Render, kiểm tra không thừa dấu xuống dòng hay khoảng trắng ở cuối giá trị.

## 7. Chạy test tự động (local)

Yêu cầu Docker Desktop đang chạy và .NET SDK 10 (xem `README.md`).

```bash
dotnet build
dotnet test        # tự bật Postgres tạm bằng Testcontainers, không đụng DB thật
```

Chạy riêng một nhóm test, ví dụ: `dotnet test --filter BeneficiaryAccessIntegrationTests`.

Chạy API local với DB Docker:

```bash
cp .env.example .env
docker compose up -d db
dotnet run --project src/DigitalVault.API
```

Ở local, `SeedDevData` tạo sẵn 9 tài khoản mẫu (`admin@`, `owner1@`, `executor1@`... `@digitalvault.dev`). Mật khẩu chung nằm trong `src/DigitalVault.BLL/Seed/DevDataSeeder.cs` và **chỉ dùng cho DB local**.
