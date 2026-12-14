# Deploy backend: Render free + GHCR + Supabase + Mailjet

User duyệt 02/12/2026. Luồng: merge vào `main` → GitHub Actions build, test, đẩy image `ghcr.io/benz2222/digitalvault-api:latest` → gọi deploy hook → Render kéo image mới.

## 1. Trước khi deploy

- [ ] Code đã merge vào `main` và job `docker` chạy xanh.
- [ ] Supabase đã có đủ migration của bản sắp deploy. Render **không** tự migrate; chạy tay theo README, mục Supabase.
- [ ] Supabase: tắt Data API (Project Settings → Data API). Nếu còn bật, role `anon` đọc/ghi được các bảng.
- [ ] GHCR: package `digitalvault-api` để public, hoặc tạo GitHub token (classic) chỉ có quyền `read:packages` để nhập vào Render. Image không chứa secret.

## 2. Mailjet (SMTP)

1. Tạo tài khoản (gói Free: 200 mail/ngày, 6.000 mail/tháng). Đăng ký được bằng Gmail.
2. **Account settings → Senders & Domains → Add a sender address**, chọn loại **Website emails** (mail giao dịch), xác minh địa chỉ gửi. Email đăng ký tài khoản thường đã được xác minh sẵn.
3. **Account settings → API Key Management**: **API Key** là SMTP username, **Secret Key** là SMTP password.

Dùng `in-v3.mailjet.com`, cổng **2525** (STARTTLS): Render free chặn 25, 465, 587. Đã gửi thử thành công từ máy dev và từ Render ngày 09/12/2026. Địa chỉ gửi `@gmail.com` có thể vào Spam (và mail tới email trường/công ty có thể bị chặn) vì không có domain riêng để ký DKIM.

**Không gửi mail tới địa chỉ giả.** Brevo (nhà cung cấp trước) đã khóa vĩnh viễn tài khoản ngày 09/12/2026, nghi do nhiều thư bị trả lại khi test bằng email `@digitalvault.dev`. Test bằng email thật dạng `<gmail>+alias@gmail.com`.

## 3. Render

**New → Web Service → Existing Image**

| Mục | Giá trị |
| --- | --- |
| Image URL | `ghcr.io/benz2222/digitalvault-api:latest` |
| Region | Singapore (không đổi được sau khi tạo) |
| Instance type | Free |
| Health Check Path | `/health` |

Biến môi trường:

| Tên | Giá trị |
| --- | --- |
| `PORT` | `8080` |
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `ReverseProxy__ClientIpHeader` | `CF-Connecting-IP` |
| `Cors__AllowedOrigins__0` | `https://digital-vault-psi.vercel.app` |
| `Google__ClientId` | Client ID web của Google |
| `Frontend__InvitationUrl` | Trang FE xử lý lời mời Executor, ví dụ `https://digital-vault-psi.vercel.app/invitations`; link trong email là `<url>?token=...`. Mặc định `http://localhost:5173/invitations`; phải là URL http/https tuyệt đối |
| `VnPay__TmnCode` | Mã website (TmnCode) VNPay. Thiếu thì chỉ tạo thanh toán trả 503 |
| `VnPay__HashSecret` | **Secret.** Khóa HMAC của VNPay |
| `VnPay__ReturnUrl` | Trang kết quả của FE, ví dụ `https://digital-vault-psi.vercel.app/payment/vnpay-return` (mặc định là localhost) |
| `VnPay__BaseUrl` | Mặc định sandbox; đổi khi lên production VNPay. IPN đăng ký tại VNPay: `https://<api-host>/api/v1/payments/vnpay/ipn` |
| `ConnectionStrings__Default` | **Secret.** Chuỗi Npgsql, Session pooler, cổng 5432 |
| `Jwt__SigningKey` | **Secret.** Ngẫu nhiên, riêng cho production |
| `Otp__HashKey` | **Secret.** Xem lưu ý bên dưới |
| `Encryption__CurrentKekVersion` | `1` |
| `Encryption__Keks__1` | **Secret.** Base64 của đúng 32 byte. Xem lưu ý bên dưới |
| `Smtp__Host` | `in-v3.mailjet.com` |
| `Smtp__Port` | `2525` |
| `Smtp__UserName` | API Key của Mailjet |
| `Smtp__Password` | **Secret.** Secret Key của Mailjet |
| `Smtp__FromAddress` | Địa chỉ đã xác minh ở Mailjet |
| `Swagger__Enabled` | `true` — bật Swagger UI (`/swagger`) để team/FE test; đặt `false` hoặc bỏ khi không cần |

Không đặt `Database__MigrateOnStartup`.

Tạo khóa ngẫu nhiên, mỗi khóa chạy một lần (Git Bash): `openssl rand -base64 32`

**Lưu ý:** `Otp__HashKey` và `Encryption__Keks__1` phải **giống** giá trị mà các máy dev đang dùng với cùng database Supabase. Khác khóa thì mã khôi phục và TOTP đã lưu không dùng được. Mất `Encryption__Keks__1` là mất dữ liệu đã mã hóa, nên lưu vào password manager.

## 4. Tự deploy khi merge

Render → service → Settings → **Deploy Hook**, copy URL. GitHub → repo → Settings → Secrets and variables → Actions → thêm `RENDER_DEPLOY_HOOK_URL`. URL này là secret; lộ thì tạo lại. Chưa có secret thì CI bỏ qua bước deploy. Bước này chỉ báo là đã yêu cầu deploy; kết quả xem ở Render.

## 5. Kiểm tra sau deploy

- [ ] `https://<service>.onrender.com/health` trả 200.
- [ ] Đăng ký bằng email thật và nhận được mã (kiểm tra cổng 2525 và sender).
- [ ] FE trên Vercel đăng nhập được, không lỗi CORS; Google login chạy (origin Vercel có trong Google Console).
- [ ] Phiên đăng nhập hiển thị IP thật của người dùng, không phải IP nội bộ. Nếu sai, rate limit đang gộp mọi người.
- [ ] Gửi link API cho FE: `https://<service>.onrender.com/api/v1`.

## 6. Giới hạn gói free

- Ngủ sau 15 phút không có request; request đầu tiên sau đó chờ khoảng 1 phút. Mở `/health` trước khi demo.
- 750 giờ/tháng cho cả workspace; đĩa mất khi restart. File tài liệu được mã hóa và lưu trong PostgreSQL (bảng `STORED_FILES`), không phụ thuộc đĩa của service; dung lượng tối đa 100 MB mỗi Owner.
- Mail đang chờ trong bộ nhớ có thể mất khi service restart; người dùng bấm gửi lại mã.
- Rollback: Render → Events, hoặc đổi image sang tag `sha-<short>`.
