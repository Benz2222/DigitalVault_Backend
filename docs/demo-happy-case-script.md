# Kịch bản demo Happy Case — AeternaVault (bản chốt 18/12/2026)

Thời lượng demo khoảng 30 phút, nhóm 5 người (3 FE + 2 BE). Web demo: https://digital-vault-psi.vercel.app/

Trước phần demo có 5 phút thuyết trình slide. Mỗi thành viên ngồi máy một lượt (khoảng 6 phút), vừa thao tác vừa nói.

**Thay đổi so với bản cũ:** bước "Dừng bàn giao" ở lượt 5 chuyển sang **ông C (còn sống)**, một tài khoản riêng được chuẩn bị sẵn. Ông A chỉ dùng ở lượt 1 và 2. Lý do: gói Free chỉ cho 1 kho, nên một tài khoản không thể vừa trống kho cho lượt 1, vừa có sẵn hồ sơ Approved cho lượt 5.

Toàn bộ luồng đã chạy thử thành công trên môi trường local ngày 18/12/2026.

## 1. Nhân vật và dữ liệu

| Nhân vật | Trạng thái trước giờ demo | Dùng ở |
| --- | --- | --- |
| **Ông A** (còn sống) | Tài khoản mới, gói Free, **chưa có kho nào** | Lượt 1, 2 |
| **Ông B** (đã mất 7 ngày) | Có 1 kho: tài sản có bí mật và tài liệu đính kèm, đã gán người thụ hưởng, đã có Executor. **Chưa có hồ sơ bàn giao** | Lượt 3, 4 (ông B không cần đăng nhập) |
| **Ông C** (còn sống) | Có 1 kho với hồ sơ bàn giao đang **Đã phê duyệt (Approved)**, chưa bấm "Bắt đầu bàn giao". Có thể hiểu: người thân tưởng ông đã mất nên gửi hồ sơ | Lượt 5 |

Câu chuyện giữ được logic: người đã mất (B) không "sống lại", người còn sống (C) là người chặn việc chiếm đoạt tài sản.

## 2. Phân công

| Lượt | Thành viên | Nội dung chính |
| --- | --- | --- |
| 1 | Phúc (FE) | Ông A: đăng nhập → tạo kho → thêm tài sản bí mật + file → gán người thụ hưởng → check-in |
| 2 | Dũng (BE) | Mở DB chứng minh mã hóa → mời Executor qua email → chấp nhận trong app → mua gói Premium qua VNPay |
| 3 | Thịnh (FE Leader) | Hồ sơ ông B: upload giấy chứng tử → thẩm định, kiểm tra chữ ký số → yêu cầu bổ sung → chat → nộp lại → phê duyệt |
| 4 | Kiệt (FE) | Bắt đầu bàn giao → cổng Người thụ hưởng: thông báo → OTP → xem bí mật, tải file → tiến trình → biên nhận → Executor hoàn tất → 2FA |
| 5 | Huy (BE) | Mở DB chứng minh chứng tử mã hóa + biên nhận → **ông C** dừng bàn giao bằng OTP → cổng Admin |

## 3. Kịch bản chi tiết

### Lượt 1 — Phúc (FE): Ông A tạo kho, tài sản bí mật và người thụ hưởng (~6 phút)

| Bước | Thao tác | Lời nói |
| --- | --- | --- |
| 1. Đăng nhập | Mở web → nhập email và mật khẩu ông A (lướt qua nút Đăng nhập Google và Quên mật khẩu) → Đăng nhập | "Em bắt đầu với vai trò Chủ sở hữu, ông A, hiện còn sống. Ngoài đăng nhập thường, hệ thống hỗ trợ đăng nhập Google và quên mật khẩu." |
| 2. Tạo kho | Quản lý kho → Tạo kho mới → tên "Kho Di Sản Số Ông A" + mô tả → Lưu | "Ông A tạo một kho lưu trữ di sản số. Hệ thống tự khởi tạo lịch Duy trì kết nối để theo dõi chủ kho còn hoạt động hay không." |
| 3. Thêm tài sản bí mật + file | Tài sản của tôi → Thêm tài sản → chọn loại (vd: Ví tiền mã hóa) → nhập tên, thông tin bí mật → tải lên 1 file mẫu (.txt hoặc .pdf) → Lưu | "Thông tin bí mật và tài liệu đính kèm không lưu dạng văn bản thường, mà được mã hóa AES-256-GCM trước khi ghi xuống database. Lát nữa bạn Dũng sẽ mở DB để kiểm chứng." |
| 4. Gán người thụ hưởng | Người thụ hưởng → nhập email người thụ hưởng, tỉ lệ 100% → Lưu | "Ông A chỉ định ai nhận tài sản nào. Khi chưa có quyết định bàn giao hợp lệ, người thụ hưởng không thấy bất kỳ thông tin gì của tài sản này." |
| 5. Check-in | Duy trì kết nối → Xác nhận còn hoạt động | "Định kỳ chủ kho xác nhận còn hoạt động để đặt lại chu kỳ. Mời bạn Dũng kiểm chứng mã hóa và demo luồng mời Người thi hành." |

### Lượt 2 — Dũng (BE): Mã hóa trong DB, mời Executor, VNPay (~6 phút)

| Bước | Thao tác | Lời nói |
| --- | --- | --- |
| 1. Chứng minh mã hóa | Chuyển sang **Supabase SQL Editor** (đã mở sẵn) → chạy câu **SQL 2.1** (bí mật tài sản) → chạy câu **SQL 2.2** (file tài sản) → chỉ vào dòng trên cùng | "Đây là tài sản ông A vừa tạo. Thông tin bí mật chỉ còn là chuỗi byte. File đính kèm trong DB cũng là ký tự vô nghĩa, kích thước lớn hơn file gốc vì có thêm nonce và tag xác thực của AES-GCM. Kể cả người quản trị database cũng không đọc được." |
| 2. Mời Executor | Quay lại web ông A → Người thi hành → nhập Gmail mới → Gửi lời mời | "Ông A mời người thân làm Người thi hành qua email. Lời mời có hạn 7 ngày, gửi tự động qua dịch vụ email Brevo." |
| 3. Chấp nhận trong app | Mở Gmail người được mời → bấm link → màn Lời mời trong app (đăng nhập đúng email) → Đồng ý | "Người được mời xác nhận ngay trong ứng dụng. Sau khi đồng ý, cổng Người thi hành xuất hiện ở menu trái mà không cần đăng nhập lại." |
| 4. (Tùy chọn) Chạm giới hạn gói Free | Tab ông A → bấm Tạo kho mới → hiện thông báo vượt giới hạn gói | "Gói Free chỉ cho 1 kho. Muốn thêm kho, ông A phải nâng cấp." |
| 5. Thanh toán VNPay | Gói dịch vụ → chọn **Premium** → Thanh toán → nhập thẻ test VNPay Sandbox → quay về web, gói đã cập nhật | "Thanh toán qua VNPay. Giao dịch thành công thì gói tự cập nhật lên Premium: 10 kho, 2 GB. Em chuyển sang bạn Thịnh demo nộp chứng tử và thẩm định." |

### Lượt 3 — Thịnh (FE Leader): Hồ sơ ông B, chứng tử, chat, thẩm định (~6 phút)

Mở sẵn 2 cửa sổ: Người thi hành của ông B và Người thẩm định.

| Bước | Thao tác | Lời nói |
| --- | --- | --- |
| 1. Upload chứng tử + gửi thẩm định | Cửa sổ Người thi hành → hồ sơ bàn giao của ông B (**đã tạo sẵn**, trạng thái Nháp) → tải lên `giay_chung_tu_ong_B.pdf` → bấm Tải xuống để kiểm tra → Gửi thẩm định | "Ông B đã mất 7 ngày và quá hạn check-in. Người thi hành phải đính kèm ít nhất 1 tệp chứng cứ mới gửi thẩm định được. Tệp tải về được bình thường, nhưng trong DB đã bị mã hóa. Lát nữa bạn Huy sẽ kiểm chứng." |
| 2. Kiểm tra chữ ký số + yêu cầu bổ sung | Cửa sổ Người thẩm định → mở hồ sơ → Kiểm tra chữ ký số → Yêu cầu bổ sung kèm ghi chú | "Người thẩm định kiểm tra chữ ký số của tài liệu. Kết quả được lưu ở BE, tải lại trang vẫn còn. Cần thêm thông tin thì bấm Yêu cầu bổ sung." |
| 3. Chat thời gian thực + nộp lại | Người thẩm định gửi 1 tin nhắn → chỉ sang cửa sổ Người thi hành, tin hiện ngay → Người thi hành trả lời kèm 1 tệp → bổ sung giấy tờ → Nộp lại thẩm định | "Hai bên trao đổi qua SignalR thời gian thực, gửi được cả tệp. Khi hồ sơ kết thúc, khung chat khóa lại để giữ nguyên lịch sử." |
| 4. Phê duyệt | Người thẩm định kiểm tra giấy tờ bổ sung → Phê duyệt → trạng thái **Đã phê duyệt (Approved)** | "Hồ sơ hợp lệ, người thẩm định ký duyệt. Mời bạn Kiệt demo bàn giao và cổng Người thụ hưởng." |

### Lượt 4 — Kiệt (FE): Bàn giao và cổng Người thụ hưởng (~6 phút)

| Bước | Thao tác | Lời nói |
| --- | --- | --- |
| 1. Bắt đầu bàn giao | Cửa sổ Người thi hành → hồ sơ ông B vừa duyệt → Bắt đầu bàn giao → xác nhận → trạng thái Đang bàn giao | "Hồ sơ đã duyệt, người thi hành bấm Bắt đầu bàn giao. Hệ thống gửi thông báo và mở quyền nhận tài sản cho người thụ hưởng." |
| 2. Thông báo | Cửa sổ Người thụ hưởng của ông B → chỉ vào chấm đỏ ở Thông báo → mở thông báo mới → số chưa đọc giảm | "Menu hiện số thông báo chưa đọc. Mở xem thì số này tự cập nhật." |
| 3. Xác thực OTP | Vào **Tài sản được hưởng** → hộp OTP bật lên **ngay khi vào trang** → Gửi mã → lấy mã 6 số từ Gmail → Xác thực → danh sách tài sản hiện ra | "Trước khi thấy tài sản, người thụ hưởng phải xác thực OTP qua email. Mã có hạn 5 phút, tối đa 5 lần thử, và mở phiên xem trong 15 phút." |
| 4. Xem bí mật + file | Xem chi tiết tài sản của ông B → Hiện bí mật → Sao chép → Tài liệu đính kèm → Xem trước → Tải xuống | "Bí mật mặc định bị che. Chỉ khi phiên OTP còn hiệu lực, hệ thống mới giải mã và trả về nội dung gốc. Tệp đính kèm được tải qua luồng có xác thực." |
| 5. Tiến trình + biên nhận | Tiến trình bàn giao (lướt các bước) → Biên nhận → Xác nhận đã nhận → xem chi tiết biên nhận | "Người thụ hưởng theo dõi tiến trình và xác nhận đã nhận. Biên nhận có mã và thời điểm xác nhận, làm bằng chứng." |
| 6. Executor hoàn tất | Cửa sổ Người thi hành → hồ sơ ông B → **Hoàn tất bàn giao** → khung chat khóa | "Người thụ hưởng đã nhận xong, người thi hành đóng hồ sơ. Khung chat chuyển sang chỉ đọc." |
| 7. Cài đặt tài khoản, 2FA | Ô tên tài khoản (bánh răng) → tab Bảo mật: bật 2FA, nhập lại mật khẩu → hiện mã QR → tab Phiên đăng nhập | "Cả 5 cổng dùng chung trang Cài đặt tài khoản: bật 2FA bằng mã QR và thu hồi phiên đăng nhập từ xa. Em chuyển sang bạn Huy cho chặng cuối." |

### Lượt 5 — Huy (BE): Chứng tử mã hóa, ông C dừng bàn giao, cổng Admin (~6 phút)

| Bước | Thao tác | Lời nói |
| --- | --- | --- |
| 1. Chứng tử và biên nhận trong DB | Supabase SQL Editor → chạy **SQL 5.1** (chứng tử) → chạy **SQL 5.2** (biên nhận) | "File chứng tử nộp ở lượt 3 có tên .pdf, nhưng nội dung trong DB không còn bắt đầu bằng `%PDF-` như mọi file PDF. Cột cuối là false: file đã bị mã hóa. Biên nhận ở lượt 4 được lưu đầy đủ: ai nhận, tài sản nào, thời điểm nào." |
| 2. Ông C dừng bàn giao bằng OTP | Cửa sổ **ông C** → Hồ sơ bàn giao → mở hồ sơ **Đã phê duyệt (Approved)** → Dừng bàn giao → lấy OTP từ Gmail ông C → nhập lý do → Xác nhận dừng | "Đây là ông C, vẫn còn sống, nhưng có người đã gửi hồ sơ báo ông qua đời và hồ sơ đã được duyệt. Chừng nào người thi hành chưa bấm Bắt đầu bàn giao, chủ kho chỉ cần xác thực OTP là dừng được. Hồ sơ bị hủy, kho mở khóa lại, lịch check-in được đặt lại. Đây là cơ chế chống chiếm đoạt tài sản." |
| 3. Admin: tổng quan + người dùng | Tab Admin → Tổng quan → Quản lý người dùng | "Trang Tổng quan thống kê người dùng, kho, hồ sơ. Danh sách người dùng xếp tài khoản mới nhất lên đầu." |
| 4. Admin: audit, cảnh báo, tích hợp | Nhật ký kiểm toán → chỉ các dòng vừa phát sinh (Handover.Halted, Beneficiary.ReceiptConfirmed, Beneficiary.AssetViewed, Legal.Approved) → bấm Mắt xem chi tiết. Cảnh báo bảo mật → đánh dấu xử lý 1 cảnh báo. Tích hợp dịch vụ → Kiểm tra kết nối **Email (Brevo)** và **VNPay** | "Mọi thao tác nhạy cảm trong buổi demo đều có trong Nhật ký kiểm toán, kèm IP. Admin xử lý cảnh báo bảo mật và kiểm tra kết nối với dịch vụ bên thứ ba. Phần demo của nhóm em xin kết thúc, em cảm ơn Hội đồng." |

## 4. Dữ liệu và tài khoản cần chuẩn bị trước

Tạo tất cả **trên web Vercel** (DB Supabase không có dữ liệu seed). Mọi email phải **nhận được thư** (Gmail thật hoặc alias `ten+abc@gmail.com`). Không dùng email giả hoặc mail tạm: nhà cung cấp email có thể khóa tài khoản vì thư bị trả về.

### 4.1. Bảng tài khoản (điền trước giờ chấm)

| Vai trò | Dùng ở | Email | Ghi chú |
| --- | --- | --- | --- |
| Ông A | 1, 2 | | Tài khoản **mới**, gói Free, **0 kho** |
| Người thụ hưởng của ông A | 1 | | Tài khoản đã có (bắt buộc có tài khoản) |
| Email mới nhận lời mời Executor | 2 | | Gmail **chưa có** trong hệ thống; mở sẵn hộp thư |
| Ông B | (chuẩn bị) | | Chỉ đăng nhập lúc chuẩn bị, không dùng khi demo |
| Executor của ông B | 3, 4 | | Ví dụ `+executor1` |
| Người thụ hưởng của ông B | 4 | | Gmail thật, mở sẵn hộp thư để lấy OTP |
| Ông C | 5 | | Gmail thật, mở sẵn hộp thư để lấy OTP |
| Executor của ông C | (chuẩn bị) | | Ví dụ `+executor2` |
| Người thẩm định | 3 (và chuẩn bị ông C) | | `+verifier1`, `+verifier2` |
| Admin | 5 | `admin@digitalvault.com` | |

### 4.2. Các bước chuẩn bị (theo thứ tự)

**Ông B** (cho lượt 3, 4):

1. Đăng ký và xác minh email ông B.
2. Tạo 1 kho → thêm 1 tài sản có thông tin bí mật → tải lên 1 tài liệu đính kèm (.txt hoặc .pdf).
3. Gán người thụ hưởng của ông B, 100%.
4. Mời Executor của ông B qua email → Executor đăng nhập và chấp nhận.
5. Executor **tạo sẵn hồ sơ bàn giao** rồi dừng (trạng thái Nháp): chưa upload, chưa gửi thẩm định.

**Ông C** (cho lượt 5):

1. Đăng ký và xác minh email ông C.
2. Tạo 1 kho → thêm 1 tài sản → gán 1 người thụ hưởng.
3. Mời Executor của ông C → Executor chấp nhận.
4. Executor tạo hồ sơ bàn giao → upload giấy chứng tử (PDF) → Gửi thẩm định.
5. Người thẩm định (người được hệ thống giao) → Phê duyệt → hồ sơ **Approved**.
6. **Dừng ở đây. Không ai bấm "Bắt đầu bàn giao".**

**Admin và hệ thống:**

- [ ] Tắt gói `hihihi` (Admin → Gói dịch vụ).
- [ ] Giữ gói Free là **1 kho** (để bước tùy chọn ở lượt 2 hiện thông báo giới hạn).
- [ ] Tạo sẵn ít nhất **1 cảnh báo bảo mật** để lượt 5 có cái xử lý, ví dụ đăng nhập sai mật khẩu nhiều lần vào một tài khoản test. Kiểm tra trang Cảnh báo bảo mật đã có dòng.
- [ ] Cooling-off = 0 (mặc định; không đặt biến `Handover__CoolingOffHours` trên Render).
- [ ] Render: SMTP Brevo cổng 2525, `VnPay__ReturnUrl` trỏ về trang kết quả trên Vercel. Bấm thử kiểm tra Email ra `Healthy`.

### 4.3. Lưu ý khi demo

- **Đăng nhập sẵn mọi tài khoản trước giờ chấm.** API giới hạn 10 lần đăng nhập mỗi phút cho mỗi IP; cả nhóm dùng chung mạng thì dễ chạm giới hạn.
- **Người thẩm định được giao ngẫu nhiên** giữa các tài khoản LegalVerifier. Mở sẵn cả `+verifier1` và `+verifier2`, hồ sơ rơi vào ai thì dùng cửa sổ đó.
- Đánh thức server Render trước 10 phút (cold start khoảng 1 phút).
- File mẫu để trên Desktop: 1 file tài liệu tài sản (lượt 1), 1 file PDF giấy chứng tử (lượt 3), 1 file giấy tờ bổ sung (lượt 3). File Notepad chứa tài khoản và text mẫu để copy.
- Supabase SQL Editor: đăng nhập trước, mở sẵn 4 tab query (mục 5), phóng to chữ. Mỗi lần chỉ chạy 1 câu.

### 4.4. FE cần kiểm tra trước

- Sau khi chấp nhận lời mời Executor, cổng Executor hiện ngay mà không phải đăng nhập lại (gọi `POST /auth/refresh` nếu cần).
- Trang "Tài sản được hưởng" hỏi OTP **ngay khi vào trang**: danh sách cũng cần OTP (`403 STEP_UP_REQUIRED`).
- Màn Tiến trình và Chi tiết biên nhận của người thụ hưởng tự dựng từ dữ liệu inheritance và response xác nhận biên nhận (không có API riêng).
- Nút Hoàn tất bàn giao của Executor: `POST /executor/cases/{id}/complete`.
- Trang Tích hợp: kiểm tra Email (`/admin/integrations/email/check`) và VNPay (`/admin/integrations/vnpay/check`).
- Bật 2FA cần nhập lại mật khẩu.

## 5. Câu SQL cho Supabase SQL Editor

Chạy từng câu một (bôi đen rồi Run). Tất cả chỉ đọc. Giờ trong kết quả là UTC (+7 ra giờ Việt Nam).

**SQL 2.1 — Bí mật tài sản (lượt 2)**

```sql
SELECT a."AssetId", a."AssetName", a."AssetType",
       length(a."EncryptedPayload") AS so_byte,
       encode(substring(a."EncryptedPayload" from 1 for 32), 'hex') AS bi_mat_luu_trong_db
FROM "DIGITAL_ASSETS" a
ORDER BY a."AssetId" DESC
LIMIT 5;
```

**SQL 2.2 — File tài sản (lượt 2)**: hợp với file .txt; với file PDF có thể dùng thêm cột `doc_duoc_nhu_pdf` như SQL 5.1.

```sql
SELECT d."FileName", d."FileType",
       d."SizeBytes" AS kich_thuoc_goc,
       length(f."Content") AS kich_thuoc_trong_db,
       encode(substring(f."Content" from 1 for 40), 'escape') AS noi_dung_trong_db
FROM "ASSET_DOCUMENTS" d
JOIN "STORED_FILES" f ON f."StorageKey" = d."StoragePath"
ORDER BY d."DocumentId" DESC
LIMIT 5;
```

**SQL 5.1 — File chứng tử (lượt 5)**

```sql
SELECT h."CaseNumber", d."DocumentType", d."FileName", d."FileType", d."SizeBytes", d."IsEncrypted",
       encode(substring(f."Content" from 1 for 16), 'hex') AS dau_file_trong_db,
       substring(f."Content" from 1 for 5) = '\x255044462d'::bytea AS doc_duoc_nhu_pdf
FROM "HANDOVER_DOCUMENTS" d
JOIN "HANDOVER_REQUESTS" h ON h."RequestId" = d."RequestId"
JOIN "STORED_FILES" f ON f."StorageKey" = d."StoragePath"
ORDER BY d."HandoverDocumentId" DESC
LIMIT 5;
```

**SQL 5.2 — Biên nhận (lượt 5)**

```sql
SELECT r."ReceiptId", h."CaseNumber", a."AssetName", u."FullName" AS nguoi_thu_huong,
       r."Status", r."ConfirmationNote", r."ConfirmedAt"
FROM "BENEFICIARY_RECEIPTS" r
JOIN "HANDOVER_CASES" c ON c."HandoverId" = r."HandoverId"
JOIN "HANDOVER_REQUESTS" h ON h."RequestId" = c."RequestId"
JOIN "BENEFICIARY_ASSIGNMENTS" b ON b."AssignmentId" = c."AssignmentId"
JOIN "DIGITAL_ASSETS" a ON a."AssetId" = b."AssetId"
JOIN "USERS" u ON u."UserId" = r."BeneficiaryId"
ORDER BY r."ConfirmedAt" DESC
LIMIT 5;
```

Cách giải thích: mọi file PDF thật bắt đầu bằng `%PDF-` (hex `255044462d`). Trong DB, file bắt đầu bằng `01...`, cột `doc_duoc_nhu_pdf` là false. Với file .txt, cột `noi_dung_trong_db` là ký tự vô nghĩa thay vì nội dung gốc, và file trong DB lớn hơn file gốc 29 byte (nonce + tag của AES-GCM). Quay lại web tải file thì mở bình thường: chỉ server có khóa mới giải mã được.
