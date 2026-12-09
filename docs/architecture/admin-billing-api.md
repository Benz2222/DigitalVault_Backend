# Admin Billing API — Gói dịch vụ, thanh toán, đăng ký, kiểm tra VNPay

> Hợp đồng cho FE (09/12/2026). Mọi endpoint bên dưới: prefix `/api/v1/admin`, **chỉ role `Admin`** (Owner/khác nhận 403, chưa đăng nhập 401). JSON camelCase, thời gian UTC (ISO 8601). Lỗi là ProblemDetails `{ type, title, status, detail, code, traceId, errors? }`.
> Migration: `AdminBilling`. Tài liệu chung (paging, lỗi, auth) xem `api-design.md`.

## 1. Quy ước

- Phân trang: `page` (1..100000, mặc định 1), `pageSize` (1..100, mặc định 20). Response `{ items, page, pageSize, totalCount }`.
- Lọc ngày `from`/`to`: ISO 8601 (ví dụ `2026-12-01T00:00:00Z`), bao gồm hai đầu, so với thời điểm **tạo**. `from > to` ⇒ 400.
- Mọi thao tác ghi đều ghi **AuditLog trong cùng transaction** (xem §8). `reason` bắt buộc cho thao tác ghi trên subscription (1..500 ký tự).
- Không bao giờ trả `HashSecret` của VNPay (kể cả độ dài / tiền tố).

## 2. VNPay: kiểm tra cấu hình

### `GET /admin/integrations/vnpay`

```json
{
  "configured": true,
  "missingItems": [],
  "tmnCodeMasked": "RS****YA",
  "baseUrl": "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",
  "returnUrl": "http://localhost:50808/payment/vnpay-return",
  "allowedReturnUrls": ["http://localhost:50808/payment/vnpay-return", "https://digital-vault-psi.vercel.app/payment/vnpay-return"]
}
```

`missingItems` chứa các mục thiếu trong `TmnCode`, `HashSecret`, `BaseUrl`, `ReturnUrl`.

### `POST /admin/integrations/vnpay/check` (không body)

Tự kiểm tra cục bộ (không gọi VNPay): các mục bắt buộc có đủ, URL hợp lệ, và ký một request mẫu rồi xác minh lại chữ ký (round-trip).

```json
{
  "ok": true,
  "checks": [
    { "name": "TmnCode", "ok": true, "message": "TmnCode is configured." },
    { "name": "HashSecret", "ok": true, "message": "HashSecret is configured." },
    { "name": "BaseUrl", "ok": true, "message": "BaseUrl is a valid URL." },
    { "name": "ReturnUrl", "ok": true, "message": "ReturnUrl is a valid URL." },
    { "name": "SignatureRoundTrip", "ok": true, "message": "A sample request was signed and its signature verified." }
  ],
  "tmnCodeMasked": "RS****YA",
  "baseUrl": "https://sandbox.vnpayment.vn/paymentv2/vpcpay.html",
  "returnUrl": "http://localhost:50808/payment/vnpay-return",
  "checkedAt": "2026-12-09T08:00:00Z",
  "note": "This check only validates the settings locally ... confirm with a sandbox payment."
}
```

Lưu ý: **một TmnCode/HashSecret có nhưng sai không thể phát hiện cục bộ** (`note` nói rõ); chỉ một giao dịch sandbox thật mới chứng minh được. `ok=false` khi thiếu/không hợp lệ (vẫn trả 200). TmnCode được che (`RS****YA`; mã dưới 6 ký tự che hoàn toàn).

## 3. Gói dịch vụ (plans)

Plan response:

```json
{ "id": 2, "name": "Premium", "price": 99000, "durationDays": 30, "maxVaults": 10, "maxStorageBytes": 2147483648,
  "isActive": true, "isFree": false, "activeSubscribers": 3, "createdAt": "2026-12-01T00:00:00Z", "updatedAt": "2026-12-01T00:00:00Z" }
```

`isFree` = `price == 0`. `activeSubscribers`: số Owner đang có đăng ký còn hạn của gói; với gói Free là số Owner (tài khoản Active) không có gói trả phí còn hạn.

| Endpoint | Body | Kết quả |
| --- | --- | --- |
| `GET /admin/subscription-plans` | | 200 mảng plan, **gồm cả gói inactive**, sắp theo giá rồi id |
| `POST /admin/subscription-plans` | `{ name, price, durationDays, maxVaults, maxStorageBytes, isActive? }` (`isActive` mặc định `true`) | 201 plan |
| `PUT /admin/subscription-plans/{id}` | `{ name, price, durationDays, maxVaults, maxStorageBytes }` | 200 plan |
| `POST /admin/subscription-plans/{id}/activate` | không | 200 plan (đã active thì không đổi, không ghi audit) |
| `POST /admin/subscription-plans/{id}/deactivate` | không | 200 plan |

Không có endpoint xóa plan.

Validation: `name` 1..100 ký tự; `price >= 0`; `maxVaults > 0`; `maxStorageBytes > 0`; gói trả phí (`price > 0`) cần `durationDays` 1..3650; gói Free lưu `durationDays = 0` (giá trị gửi lên bị bỏ qua).

Quy tắc:

- Tên plan duy nhất, **không phân biệt hoa thường** ⇒ 409 `PLAN_NAME_DUPLICATE`.
- Chỉ có **một** gói Free (price 0): tạo thêm gói price 0 (hoặc đổi gói trả phí về 0) ⇒ 409 `FREE_PLAN_ALREADY_EXISTS`.
- Gói Free: được đổi tên/giới hạn; **không** được đổi thành trả phí hoặc deactivate ⇒ 422 `FREE_PLAN_PROTECTED`. (Hệ thống nhận diện gói Free theo giá 0, nên đổi tên không làm hỏng giới hạn Free.)
- Plan không tồn tại ⇒ 404 `NOT_FOUND`.
- Plan bị deactivate biến mất khỏi `GET /subscription-plans` của Owner và không thể mua (`POST /payments/vnpay` ⇒ 422 `PLAN_NOT_PURCHASABLE`). Người đang dùng gói đó vẫn giữ quyền lợi đến khi hết hạn (không có lỗi `PLAN_IN_USE`).

## 4. Thanh toán (payments)

Payment response (dùng cho cả list và chi tiết):

```json
{
  "transactionId": 15, "userId": 7, "userEmail": "owner@example.com", "userFullName": "Nguyen Van A",
  "planId": 2, "planName": "Premium", "amount": 99000, "status": "Failed",
  "txnRef": "DV20261209140000A1B2C3D4E5F6", "vnpTransactionNo": "14123456", "bankCode": "NCB",
  "responseCode": "24", "transactionStatus": "02", "failureReason": "Khách hàng đã hủy giao dịch.",
  "confirmedBy": "Return", "createdAt": "2026-12-09T07:00:00Z", "paidAt": null
}
```

- `status`: `Pending` | `Success` | `Failed`.
- `confirmedBy`: `Ipn` (VNPay gọi server) | `Return` (trình duyệt về FE rồi FE gọi `GET /payments/vnpay/return`) | `Admin` (dành cho thao tác tay sau này, hiện chưa có endpoint) | `null` khi còn Pending.
- `failureReason`: tiếng Việt, chỉ có khi `status = Failed` (ánh xạ từ `responseCode`, xem §7); các trạng thái khác `null`.
- `bankCode`, `vnpTransactionNo`, `responseCode`, `transactionStatus` chỉ có sau khi VNPay trả kết quả. Giao dịch cũ (trước migration) có thể thiếu `bankCode`/`confirmedBy`.

### `GET /admin/payments`

Mới nhất trước. Query (đều tùy chọn):

| Param | Ý nghĩa |
| --- | --- |
| `status` | `Pending` / `Success` / `Failed` (không phân biệt hoa thường; sai ⇒ 400) |
| `planId`, `userId` | lọc chính xác |
| `search` | chứa trong họ tên hoặc email người mua (không phân biệt hoa thường) |
| `transactionCode` | chứa trong `txnRef` (mã của hệ thống) **hoặc** `vnpTransactionNo` (mã VNPay) |
| `from`, `to` | theo `createdAt` |
| `page`, `pageSize` | phân trang |

### `GET /admin/payments/{id}`

Chi tiết một giao dịch (cùng shape). Không tồn tại ⇒ 404.

## 5. Đăng ký (subscriptions)

Subscription item:

```json
{ "subscriptionId": 4, "userId": 7, "userEmail": "owner@example.com", "userFullName": "Nguyen Van A",
  "planId": 2, "planName": "Premium", "status": "Active", "startsAt": "2026-12-09T07:00:00Z",
  "expiresAt": "2027-01-08T07:00:00Z", "createdAt": "2026-12-09T07:00:00Z", "source": "Payment" }
```

- `status` là trạng thái **hiệu lực**: `Active` (chưa hết hạn) | `Expired` (đã hết hạn **hoặc** bị gói khác thay thế; một dòng lưu Active nhưng quá hạn cũng hiển thị Expired) | `Cancelled` (Admin hủy).
- `source`: `Payment` (mua qua VNPay) | `AdminGrant` (Admin cấp).

### `GET /admin/subscriptions`

Query: `planId`, `status` (`Active|Expired|Cancelled`, sai ⇒ 400), `search` (tên/email), `from`, `to` (theo `createdAt`), `page`, `pageSize`. Mới nhất trước.

### `GET /admin/subscriptions/{userId}`

```json
{
  "userId": 7, "userEmail": "owner@example.com", "userFullName": "Nguyen Van A",
  "current": { "planId": 2, "planName": "Premium", "isFree": false, "maxVaults": 10, "maxStorageBytes": 2147483648,
               "startDate": "2026-12-09T07:00:00Z", "endDate": "2027-01-08T07:00:00Z",
               "usage": { "vaultCount": 2, "storageUsedBytes": 1048576 } },
  "history": [ { "subscriptionId": 4, "...": "như subscription item" } ]
}
```

`current` giống `GET /me/subscription` của Owner (Free: `startDate`/`endDate` null). `history`: mọi dòng đăng ký của Owner, mới nhất trước. User không tồn tại ⇒ 404; user không phải Owner ⇒ 422 `TARGET_NOT_OWNER`.

### Ghi (trả về cùng shape `GET /admin/subscriptions/{userId}` sau khi cập nhật)

| Endpoint | Body | Ghi chú |
| --- | --- | --- |
| `POST /admin/subscriptions/{userId}/grant` | `{ planId, durationDays?, reason }` | `durationDays` 1..3650, mặc định `plan.durationDays` |
| `POST /admin/subscriptions/{userId}/extend` | `{ days, reason }` | `days` 1..3650 |
| `POST /admin/subscriptions/{userId}/cancel` | `{ reason }` | hủy mọi gói trả phí còn hạn ⇒ Owner về Free |

Quy tắc và lỗi:

- `grant`: Owner phải tồn tại (404) và có role Owner (422 `TARGET_NOT_OWNER`); plan phải tồn tại (404), **trả phí** (gói Free ⇒ 422 `FREE_PLAN_NOT_GRANTABLE`, muốn về Free thì dùng `cancel`) và đang active (422 `PLAN_NOT_PURCHASABLE`). Ngữ nghĩa giống mua: cùng gói đang còn hạn ⇒ **cộng dồn** vào ngày hết hạn; gói khác ⇒ gói cũ chuyển `Expired` (bị thay thế) và gói mới bắt đầu ngay.
- `extend`: cần Owner đang có gói trả phí còn hạn, nếu không 422 `SUBSCRIPTION_NOT_ACTIVE`.
- `cancel`: nếu không có gói trả phí còn hạn ⇒ 422 `SUBSCRIPTION_NOT_ACTIVE`. Dòng bị hủy có `status = Cancelled`.
- `reason` rỗng/quá 500 ký tự, `days`/`durationDays` ngoài khoảng ⇒ 400 `VALIDATION_FAILED`.

## 6. Thay đổi cho Owner API

- `POST /payments/vnpay` body `{ planId, returnUrl? }`. `returnUrl` (tùy chọn) phải **khớp** (đã chuẩn hóa: không phân biệt hoa thường, bỏ khoảng trắng và dấu `/` cuối) một mục trong danh sách cho phép: `VnPay:ReturnUrl` + `VnPay:AllowedReturnUrls` (mặc định gồm `http://localhost:50808/payment/vnpay-return` và `https://digital-vault-psi.vercel.app/payment/vnpay-return`). Không khớp (kể cả có query/fragment, sai host, không phải http/https) ⇒ 400 `INVALID_RETURN_URL`, không tạo giao dịch. Bỏ trống ⇒ dùng `VnPay:ReturnUrl`. Việc xác minh kết quả (`GET /payments/vnpay/return`, IPN) chỉ dựa trên các tham số `vnp_*` nên không phụ thuộc `returnUrl` đã dùng. Bổ sung mục cho phép qua cấu hình `VnPay__AllowedReturnUrls__0=...` (các mục cấu hình được **thêm vào** danh sách mặc định).
- `GET /payments` (danh sách của Owner) thêm `failureReason` (tiếng Việt, chỉ khi `Failed`) và `bankCode`.

## 7. Bảng trạng thái và mã VNPay

Trạng thái thanh toán: `Pending`, `Success`, `Failed`.
Trạng thái đăng ký (hiệu lực): `Active`, `Expired`, `Cancelled`. Nguồn: `Payment`, `AdminGrant`. `confirmedBy`: `Ipn`, `Return`, `Admin`.

| `responseCode` | `failureReason` |
| --- | --- |
| 07 | Trừ tiền thành công nhưng giao dịch bị nghi ngờ (gian lận, bất thường). |
| 09 | Thẻ/tài khoản chưa đăng ký dịch vụ Internet Banking tại ngân hàng. |
| 10 | Khách hàng xác thực thông tin thẻ/tài khoản sai quá 3 lần. |
| 11 | Đã hết thời gian chờ thanh toán. |
| 12 | Thẻ/tài khoản của khách hàng bị khóa. |
| 13 | Khách hàng nhập sai mật khẩu xác thực giao dịch (OTP). |
| 24 | Khách hàng đã hủy giao dịch. |
| 51 | Tài khoản không đủ số dư để thực hiện giao dịch. |
| 65 | Tài khoản đã vượt quá hạn mức giao dịch trong ngày. |
| 75 | Ngân hàng thanh toán đang bảo trì. |
| 79 | Khách hàng nhập sai mật khẩu thanh toán quá số lần quy định. |
| 99 | Lỗi khác không xác định từ VNPay. |
| mã khác / thiếu / `00` (giao dịch Failed vì `transactionStatus` khác `00`) | Thanh toán không thành công (mã lỗi không xác định). |

Ghi chú: mã **07** (đã trừ tiền nhưng nghi ngờ gian lận) được ghi là `Failed`; Admin phải xử lý thủ công (đối soát với VNPay, dùng `grant` nếu cần bù gói).

## 8. Mã lỗi

| HTTP | `code` | Khi nào |
| --- | --- | --- |
| 400 | `VALIDATION_FAILED` | Input sai (`errors` theo field), `status` lọc không hợp lệ, `from > to` |
| 400 | `INVALID_RETURN_URL` | `returnUrl` ngoài danh sách cho phép |
| 401 / 403 | | Chưa đăng nhập / không phải Admin |
| 404 | `NOT_FOUND` | Plan / payment / user không tồn tại |
| 409 | `PLAN_NAME_DUPLICATE` | Tên plan đã tồn tại (không phân biệt hoa thường) |
| 409 | `FREE_PLAN_ALREADY_EXISTS` | Đã có gói Free |
| 409 | `CONCURRENCY_CONFLICT` / `DUPLICATE_DATA` | Xung đột ghi đồng thời (thử lại) |
| 422 | `FREE_PLAN_PROTECTED` | Đổi gói Free thành trả phí hoặc deactivate gói Free |
| 422 | `FREE_PLAN_NOT_GRANTABLE` | `grant` gói Free |
| 422 | `PLAN_NOT_PURCHASABLE` | `grant` gói đang inactive (Owner: mua gói inactive/Free) |
| 422 | `TARGET_NOT_OWNER` | User không có role Owner |
| 422 | `SUBSCRIPTION_NOT_ACTIVE` | `extend`/`cancel` khi không có gói trả phí còn hạn |

## 9. Audit

Ghi cùng transaction với thay đổi; `userId` = Admin thao tác; `details` chứa tóm tắt thay đổi và `reason` (đặt đầu chuỗi), tối đa **1000** ký tự (cột `AUDIT_LOGS.Details` varchar(1000)). Xem qua `GET /admin/audit-logs`.

| `action` | `entityType` | `entityId` |
| --- | --- | --- |
| `Admin.PlanCreated`, `Admin.PlanUpdated`, `Admin.PlanActivated`, `Admin.PlanDeactivated` | `SubscriptionPlan` | `planId` |
| `Admin.SubscriptionGranted`, `Admin.SubscriptionExtended`, `Admin.SubscriptionCancelled` | `UserSubscription` | `subscriptionId` (hủy nhiều dòng ⇒ mỗi dòng một bản ghi) |
| `Admin.VnPayChecked` | `Integration` | `null` |

## 10. Quy tắc nghiệp vụ đã chốt

- Đổi giá plan chỉ ảnh hưởng **lần mua mới** (số tiền đã trả lưu trong từng payment).
- Đổi `durationDays` của plan áp dụng cho các thanh toán **được xác nhận sau thời điểm đổi** (kể cả payment Pending tạo trước đó).
- Đổi giới hạn (`maxVaults`, `maxStorageBytes`) áp dụng **ngay** cho người đang dùng gói.
- Dữ liệu vượt giới hạn (hạ gói, hết hạn, hủy) **được giữ nguyên và vẫn xem được**; chỉ chặn tạo mới (vault/upload) bằng `PLAN_VAULT_LIMIT_REACHED` / `PLAN_STORAGE_LIMIT_REACHED`.
- Hết hạn được tính khi đọc (`Active` và `expiresAt > now`), không có job nền.
- Grant/extend/cancel chỉ áp dụng cho user có role Owner.

## 11. Ngoài phạm vi (chưa làm)

Hoàn tiền (refund), xuất CSV, VNPay `querydr` (đối soát), thống kê doanh thu, email nhắc hết hạn, job tự đóng giao dịch Pending quá hạn, và endpoint Admin tự xác nhận thanh toán (`confirmedBy = Admin` chỉ là giá trị dự phòng).
