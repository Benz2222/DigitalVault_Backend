# Ghi chú chuẩn bị demo Happy Case (đối chiếu BE)

Đối chiếu file `KichBan_Demo_HappyCase_AeternaVault.docx` với code BE và dữ liệu Supabase, ngày 18/12/2026.
Web demo: Vercel → API trên Render → DB Supabase. Seed dev (`DevDataSeeder`) **không chạy trên Supabase**, nên mọi dữ liệu demo phải tạo tay trên web.

## 1. Vấn đề cần nhóm chốt: ai demo "Dừng bàn giao"?

Kịch bản (mục 1 và mục 4) ghi **ông A còn sống + có sẵn 1 hồ sơ Approved**, dùng ở lượt 1, 2 và 5 (lượt 5 bước 2: ông A dừng bàn giao bằng OTP).

Vướng mắc:

- Ông A dùng gói **Free** (lượt 2 mua Premium qua VNPay). Gói Free cho **1 kho chưa đóng**; kho đang bàn giao vẫn tính.
- Muốn có hồ sơ Approved thì ông A phải có sẵn 1 kho trước giờ demo → lượt 1 bấm "Tạo kho mới" bị chặn `PLAN_VAULT_LIMIT_REACHED`.
- Ông B (đã mất) không dùng được cho bước này: ông B không đăng nhập, và sau lượt 4 hồ sơ của ông B đã là `In_Progress` (chỉ dừng được ở `Draft`, `Pending_Legal`, `Additional_Info`, `Approved`).
- Hồ sơ Approved **không cần Premium**: luồng bàn giao không kiểm tra gói. Gói chỉ giới hạn tạo kho (Free 1 kho) và dung lượng tài liệu Owner upload (Free 50 MB).

Các lựa chọn:

| Cách | Làm gì | Ảnh hưởng kịch bản |
| --- | --- | --- |
| 1 | Bỏ bước "Dừng bàn giao" khỏi lượt 5 | Ông A chỉ cần 1 tài khoản mới, trống |
| 2 (đề xuất) | Dùng tài khoản Owner thứ ba ("ông C còn sống", gói Free, 1 kho + hồ sơ Approved) cho bước dừng | Sửa lời thoại lượt 5 bước 2 |
| 3 | Ông A dùng 2 tài khoản cùng tên hiển thị: 1 trống (lượt 1, 2), 1 có hồ sơ Approved (lượt 5) | Không đổi lời thoại |

**Trạng thái:** đã chốt **cách 2** (18/12/2026): thêm ông C. Kịch bản đầy đủ và dữ liệu cần chuẩn bị: `docs/demo-happy-case-script.md`.

## 2. Dữ liệu cần tạo trước (trên web Vercel)

Mỗi tài khoản phải là **email nhận được thư** (Gmail thật hoặc alias `+...`): OTP, xác minh email, lời mời đều gửi qua mail. Không dùng địa chỉ giả hoặc mail tạm (nhà cung cấp SMTP từng khóa tài khoản vì bounce).

| Vai trò | Cần có | Ghi chú |
| --- | --- | --- |
| Ông A (lượt 1, 2) | Tài khoản mới, gói Free, **0 kho** | User mới nhất → hiện trên cùng danh sách Admin |
| Người dừng bàn giao (lượt 5) | Theo cách chọn ở mục 1: 1 kho + hồ sơ **Approved**, chưa bấm "Bắt đầu bàn giao" | Gmail thật để nhận OTP |
| Ông B (lượt 3, 4) | 1 kho: tài sản có bí mật **+ ít nhất 1 file đính kèm**, người thụ hưởng, Executor đã chấp nhận lời mời, **chưa có hồ sơ nào mở** | BE không kiểm tra "quá hạn check-in 7 ngày" khi mở hồ sơ; chi tiết này chỉ là lời kể |
| Executor của ông B (lượt 3, 4) | Tài khoản Executor (đã có `+executor1`, `+executor2`) | Mời qua email, không cần hồ sơ chuyên gia đã xác minh |
| Verifier (lượt 3) | `+verifier1` / `+verifier2` | Đã có khóa ký số trên Supabase |
| Người thụ hưởng của ông B (lượt 4) | Tài khoản Gmail thật | Mở sẵn Gmail để lấy OTP |
| Email nhận lời mời Executor (lượt 2) | Gmail **chưa có** trong hệ thống | |
| Admin (lượt 5) | `admin@digitalvault.com` | Đang Active |

Dọn trước giờ chấm:

- Admin **tắt gói `hihihi`** (1.000.000.000 VND, đang bật, sẽ hiện trong danh sách gói).
- Cooling-off: `SYSTEM_SETTINGS` đang trống → mặc định 0. Không đặt `Handover__CoolingOffHours` trên Render.

## 3. Chỗ FE phải tự xử lý (BE không có API riêng)

- **Lượt 2 bước 3 — "Cổng Người thi hành xuất hiện ngay, không cần đăng nhập lại":** `POST /invitations/{id}/accept` không trả token mới. Role `Executor` nằm trong access token, nên sau khi chấp nhận FE phải gọi `POST /auth/refresh` để lấy token có role mới.
- **Lượt 4 bước 5 — "Tiến trình bàn giao":** Beneficiary **không** gọi được `GET /handover-cases/{id}/timeline` (chỉ Owner/Executor/LegalVerifier/Admin). FE dựng các bước từ `status`, `grantedAt`, `receivedAt` của `GET /beneficiary/inheritances` hoặc `/inheritances/{grantId}`.
- **Lượt 4 bước 5 — "Chi tiết biên nhận":** không có GET riêng. Dùng response của `POST /beneficiary/inheritances/{grantId}/receipt` (`receiptId`, `confirmedAt`, `note`...) hoặc `receivedAt` trong chi tiết tài sản.
- **Lượt 5 bước 4 — "Kiểm tra kết nối Mailjet / VNPay":** email và VNPay là 2 endpoint khác nhau (xem mục 4). Nhà cung cấp email hiện là **Brevo**, sửa lời thoại cho đúng.

## 4. Thay đổi API mới (18/12/2026) — cho FE

### `GET /api/v1/admin/users`

Không đổi request/response. Thứ tự đổi thành **mới nhất trước** (`createdAt` giảm dần, rồi `userId` giảm dần). FE bỏ sắp xếp phía client nếu có.

### `GET /api/v1/admin/integrations`

Có thêm phần tử `code = "email"`:

```json
{
  "code": "email",
  "displayName": "Email delivery (SMTP)",
  "provider": "SMTP <host>:<port>",
  "isEnabled": true,
  "lastCheckedAt": null,
  "lastCheckStatus": "NotChecked"
}
```

`provider` chỉ có host và cổng (không có tài khoản/mật khẩu). Nếu dòng `email` đã được lưu trong DB từ trước, `provider` là giá trị đã lưu.

### `POST /api/v1/admin/integrations/email/check`

Kết nối SMTP, đăng nhập rồi ngắt — **không gửi mail**. Response (giống các integration khác):

```json
{
  "code": "email",
  "provider": "SMTP <host>:<port>",
  "healthy": true,
  "status": "Healthy",
  "message": "SMTP <host>:<port> connected and authenticated.",
  "checkedAt": "2026-12-18T10:00:00Z"
}
```

`status` là một trong:

- `Healthy`: kết nối và đăng nhập được.
- `Unhealthy`: lỗi kết nối hoặc sai tài khoản (`message` chỉ có tên loại lỗi).
- `NotConfigured`: server chưa cấu hình SMTP.

Không đổi: VNPay vẫn kiểm tra qua `GET /api/v1/admin/integrations/vnpay` và `POST /api/v1/admin/integrations/vnpay/check`.

## 5. Checklist trước giờ chấm (phần BE)

- [ ] Merge vào `main` và deploy Render bản có 2 thay đổi ở mục 4.
- [ ] Render: SMTP Brevo cổng **2525** (Render free chặn 25/465/587); bấm thử "Kiểm tra kết nối" email ra `Healthy`.
- [ ] Render: `VnPay__ReturnUrl` trỏ về trang kết quả trên Vercel; thanh toán thử 1 lần bằng thẻ test sandbox.
- [ ] Đánh thức Render 10 phút trước (cold start khoảng 1 phút).
- [ ] Câu SQL cho lượt 2 và lượt 5: DB là **PostgreSQL (Supabase SQL Editor)**, không phải SQL Server; dùng `LIMIT` thay `TOP`. Bảng: `"DIGITAL_ASSETS"` (cột `"EncryptedPayload"`), `"HANDOVER_DOCUMENTS"` (metadata) + `"STORED_FILES"` (nội dung file mã hóa), `"BENEFICIARY_RECEIPTS"`. Tên bảng/cột viết hoa phải đặt trong dấu nháy kép.
