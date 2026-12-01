# Đặc tả đề tài — LegacyVault

> Nguồn: đặc tả đề tài do user cung cấp (ảnh chụp, 01/12/2026). Đây là **nguồn yêu cầu gốc**; mọi tài liệu trong `docs/architecture/` và `docs/database/` phải truy ngược được về đây.
> Ảnh gốc bị cắt ở dòng cuối của phần System Administrator — nếu còn yêu cầu phía sau, cần bổ sung.

**LegacyVault — Hệ thống Quản lý Di sản số & Bàn giao Tài sản Kỹ thuật số**
*Digital Heritage Management & Digital Asset Handover System*

Vai trò: **Vault Owner**, **Digital Executor / Trustee**, **Beneficiary**, **Legal Verifier / Notary**, **System Administrator**.

## 1. Yêu cầu gốc theo vai trò

### Vault Owner (Chủ sở hữu Kho lưu trữ)
- **OWN-1** Tạo và mã hóa hồ sơ tài sản số (tài khoản ngân hàng, ví crypto, mạng xã hội, tài liệu quan trọng).
- **OWN-2** Chỉ định người thụ hưởng cụ thể cho từng tài sản hoặc nhóm tài sản.
- **OWN-3** Thiết lập cơ chế "Dead Man's Switch" (kiểm tra định kỳ còn sống) và thời gian chờ trước khi kích hoạt bàn giao.
- **OWN-4** Tải lên và mã hóa đầu-cuối các tài liệu pháp lý liên quan (di chúc, giấy tờ sở hữu).
- **OWN-5** Xem nhật ký hoạt động và lịch sử truy cập vào kho lưu trữ của mình.
- **OWN-6** Cập nhật hoặc thu hồi quyền truy cập của người thi hành bất kỳ lúc nào khi còn hoạt động.

### Digital Executor / Trustee (Người thi hành Di chúc số)
- **EXE-1** Nhận thông báo kích hoạt quy trình bàn giao khi chủ sở hữu không phản hồi kiểm tra định kỳ.
- **EXE-2** Xem danh sách tài sản được ủy quyền quản lý và hướng dẫn bàn giao từ chủ sở hữu.
- **EXE-3** Gửi yêu cầu xác minh pháp lý (giấy chứng tử) lên hệ thống để mở khóa kho lưu trữ.
- **EXE-4** Theo dõi tiến độ bàn giao từng tài sản cho các người thụ hưởng tương ứng.
- **EXE-5** Trao đổi tài liệu xác minh với Người xác minh pháp lý qua kênh tích hợp trong hệ thống.

### Beneficiary (Người thụ hưởng)
- **BEN-1** Nhận thông báo khi có tài sản số được bàn giao cho mình.
- **BEN-2** Xem danh sách và chi tiết tài sản được thừa kế sau khi xác thực danh tính (OTP/KYC).
- **BEN-3** Tải xuống tài liệu hoặc khóa truy cập tài sản đã được giải mã.
- **BEN-4** Xác nhận đã nhận bàn giao để đóng hồ sơ tài sản tương ứng trong hệ thống.

### Legal Verifier / Notary (Người xác minh Pháp lý)
- **LEG-1** Xem xét và phê duyệt/từ chối yêu cầu xác minh giấy chứng tử từ Người thi hành.
- **LEG-2** Xác thực chữ ký số và tính hợp lệ của tài liệu pháp lý được tải lên.
- **LEG-3** Ký xác nhận điện tử để cấp phép mở khóa kho lưu trữ tương ứng.
- **LEG-4** Xem lịch sử các hồ sơ đã xác minh và trạng thái pháp lý liên quan.

### System Administrator (Quản trị viên Hệ thống)
- **ADM-1** Quản lý danh mục người dùng, vai trò và phân quyền truy cập (RBAC) cho từng vai trò trong hệ thống.
- **ADM-2** Giám sát nhật ký bảo mật (Audit Log) và cảnh báo truy cập bất thường vào các kho lưu trữ.
- **ADM-3** Cấu hình chính sách mã hóa, sao lưu dữ liệu và quy tắc mặc định cho Dead Man's Switch.
- **ADM-4** Quản lý tích hợp với dịch vụ xác thực bên thứ ba (eKYC, chữ ký số, cổng công chứng điện tử). *(ảnh bị cắt sau dòng này)*

## 2. Đối chiếu với thiết kế hiện tại và database

Trạng thái: ✅ đã có trong blueprint + DB · 🟡 có một phần · ❌ chưa có / mâu thuẫn.

| Mã | Yêu cầu | Blueprint (`docs/architecture/`) | DB `DigitalVaultDB` | Trạng thái | Cần làm |
| --- | --- | --- | --- | --- | --- |
| OWN-1 | Tạo & mã hóa hồ sơ tài sản | Asset + `secret` mã hóa AES-GCM | `DIGITAL_ASSETS` không có cột dữ liệu mã hóa | 🟡 | Thêm `EncryptedPayload` (review S4) |
| OWN-2 | Người thụ hưởng cho **từng tài sản hoặc nhóm tài sản** | Phân bổ theo từng tài sản | `BENEFICIARY_ASSIGNMENTS` theo tài sản | 🟡 | "Nhóm tài sản" chưa có → **Quyết định G2** |
| OWN-3 | Dead Man's Switch + thời gian chờ | ProofOfLife 90+30 ngày (R6), chỉ mở hồ sơ | `PROOF_OF_LIFE` (Frequency, GracePeriod) | ✅ | — |
| OWN-4 | Upload & **mã hóa đầu-cuối** di chúc, giấy tờ sở hữu | Mã hóa phía server; E2EE ghi là ngoài scope | `ASSET_DOCUMENTS` không có loại tài liệu | ❌ | **Quyết định G1** (E2EE); thêm `DocumentType` (Will, OwnershipProof…) |
| OWN-5 | Nhật ký hoạt động **và lịch sử truy cập vào kho** | Chỉ `/me/activity` (hành động của chính Owner) | `AUDIT_LOGS` có `EntityType/EntityId` | 🟡 | Thêm API "access log của kho" (ai đã xem/tải gì trong kho của tôi) |
| OWN-6 | Cập nhật/thu hồi Executor bất kỳ lúc nào khi còn sống | Nominate/revoke Executor | `EXECUTOR_ASSIGNMENTS` | ✅ | — |
| EXE-1 | Thông báo kích hoạt khi Owner không phản hồi | ProofOfLifeJob mở hồ sơ → notify Executor | `PROOF_OF_LIFE`, `NOTIFICATIONS` | ✅ | — |
| EXE-2 | Danh sách tài sản được ủy quyền **+ hướng dẫn bàn giao từ Owner** | Executor xem tài sản (không bí mật) | Không có cột/bảng "hướng dẫn bàn giao" | ❌ | Thêm `HandoverInstructions` (theo kho và/hoặc tài sản) |
| EXE-3 | Gửi xác minh pháp lý (giấy chứng tử) để mở khóa kho | Chỉ Executor được giao nộp; submit → LegalVerifier | `HANDOVER_DOCUMENTS`, `LEGAL_VERIFICATIONS` (thiếu `DocumentType`) | 🟡 | Thêm `DocumentType` (review B1) |
| EXE-4 | Theo dõi tiến độ **từng tài sản** cho từng người thụ hưởng | Grant theo phân bổ | `HANDOVER_CASES` theo phân bổ | ✅ | API tiến độ theo case |
| EXE-5 | **Trao đổi tài liệu** với LegalVerifier qua kênh tích hợp | Chat để "phase sau"; chỉ có request-info/comment | `CONVERSATIONS`, `MESSAGES` (thiếu bảng thành viên) | ❌ | **Quyết định G3** — kéo kênh trao đổi vào scope |
| BEN-1 | Thông báo khi được bàn giao | Release → notify | `NOTIFICATIONS` | ✅ | — |
| BEN-2 | Xem tài sản sau xác thực **OTP/KYC** | OTP step-up | Không có bảng OTP/KYC | 🟡 | OTP lưu DB (review S7); KYC → **Quyết định G4** |
| BEN-3 | Tải tài liệu / khóa truy cập đã giải mã | Có | `ASSET_DOCUMENTS`, `ENCRYPTION_KEYS` | ✅ | — |
| BEN-4 | Xác nhận đã nhận để đóng hồ sơ tài sản | Receipt → Received | `BENEFICIARY_RECEIPTS` | ✅ | — |
| LEG-1 | Phê duyệt/từ chối giấy chứng tử | Approve/Reject/Request-info | `LEGAL_VERIFICATIONS` | ✅ | — |
| LEG-2 | **Xác thực chữ ký số** của tài liệu pháp lý | Chữ ký số PKI ghi là ngoài scope | `DIGITAL_SIGNATURES` (chỉ gắn thẩm định) | ❌ | **Quyết định G4** |
| LEG-3 | **Ký xác nhận điện tử** để mở khóa kho | Approve không có chữ ký | `DIGITAL_SIGNATURES` | ❌ | **Quyết định G4** |
| LEG-4 | Lịch sử hồ sơ đã xác minh | `/legal/cases` lọc status | `LEGAL_VERIFICATIONS` | ✅ | — |
| ADM-1 | Quản lý user, role, **phân quyền (RBAC) cho từng vai trò** | Role cố định, policy trong code | `ROLES`, `USER_ROLES`; không có bảng permission | 🟡 | **Quyết định G5** (ma trận quyền cấu hình được?) |
| ADM-2 | Giám sát audit log + **cảnh báo truy cập bất thường** | Chỉ tra cứu audit | `AUDIT_LOGS` | ❌ | Thêm "Security alerts": luật phát hiện (đăng nhập sai nhiều, tải hàng loạt, truy cập ngoài phạm vi) |
| ADM-3 | Cấu hình **chính sách mã hóa, sao lưu**, mặc định Dead Man's Switch | SystemSettings (SLA, PoL) | Không có bảng cấu hình | 🟡 | Bảng `SYSTEM_SETTINGS`; xoay vòng khóa (key rotation); sao lưu = cấu hình/ghi nhận, không tự backup DB |
| ADM-4 | Tích hợp bên thứ ba (eKYC, chữ ký số, công chứng điện tử) | Không có | Không có | ❌ | **Quyết định G4** (mock/adapter) |

**Tổng (23 yêu cầu):** 9 ✅ · 7 🟡 · 7 ❌ (OWN-4, EXE-2, EXE-5, LEG-2, LEG-3, ADM-2, ADM-4 — trong đó LEG-2/LEG-3/ADM-4 cùng một quyết định G4).

## 3. Thay đổi về thuật ngữ

| Đặc tả | Tên trong code/DB |
| --- | --- |
| Vault Owner | `Owner` |
| Digital Executor / Trustee | `Executor` |
| Beneficiary | `Beneficiary` |
| Legal Verifier / Notary | `LegalVerifier` |
| System Administrator | `Admin` |

## 4. Quyết định đã chốt (01/12/2026)

| # | Quyết định | Áp dụng cho |
| --- | --- | --- |
| G1 | **Mã hóa phía server** (AES-256-GCM, envelope; HTTPS khi truyền). Không làm E2EE thật; báo cáo đồ án giải thích rõ giới hạn "server giữ khóa" | OWN-1, OWN-4 |
| G2 | **Kho (vault) = nhóm tài sản.** Owner chỉ định người thụ hưởng cho từng tài sản hoặc cho cả kho (tạo phân bổ hàng loạt cho mọi tài sản trong kho). Không thêm bảng nhóm | OWN-2 |
| G3 | **Kênh trao đổi theo hồ sơ, qua REST**: mỗi hồ sơ bàn giao có một luồng tin nhắn + file đính kèm giữa Executor và LegalVerifier được giao (dùng `CONVERSATIONS`/`MESSAGES`). Realtime (SignalR) làm sau | EXE-5 |
| G4 | **Adapter + giả lập** cho bên thứ ba: `IKycProvider`, `ISignatureService`, `INotaryGateway` có bản mock. Chữ ký xác nhận của LegalVerifier dùng chữ ký số thật (RSA/ECDSA, khóa do hệ thống cấp cho verifier) và kiểm tra được. Admin xem cấu hình/kiểm tra kết nối các tích hợp | BEN-2, LEG-2, LEG-3, ADM-4 |
| G5 | **Role cố định** (5 role); Admin gán role cho user và xem **ma trận quyền (chỉ đọc)**. Không thêm bảng permission | ADM-1 |

## 5. Việc phát sinh từ đặc tả (đã đưa vào thiết kế)

| Yêu cầu | Việc cần làm | Ở đâu |
| --- | --- | --- |
| OWN-4 | `ASSET_DOCUMENTS.DocumentType` (`Will`, `OwnershipProof`, `Other`) | database-review B13 |
| OWN-5 | API "lịch sử truy cập kho": Owner xem ai đã xem/tải gì trong kho của mình (từ `AUDIT_LOGS`) | api-design §4 |
| EXE-2 | **Hướng dẫn bàn giao** của Owner (theo kho và theo tài sản), mã hóa, Executor đọc được khi hồ sơ đã mở | database-review B14 |
| EXE-5 | Kênh trao đổi theo hồ sơ (G3); cần bảng thành viên hội thoại hoặc gắn chặt hội thoại với hồ sơ | database-review B11 |
| LEG-2, LEG-3 | Ký xác nhận khi Approve (`DIGITAL_SIGNATURES`), lưu khóa công khai của verifier; xác thực chữ ký tài liệu qua `ISignatureService` | database-review B15 |
| BEN-2 | Bước KYC (mock) trước khi Beneficiary xem tài sản lần đầu, cộng OTP step-up | database-review B16 |
| ADM-2 | **Cảnh báo truy cập bất thường**: job quét `AUDIT_LOGS` theo luật (đăng nhập sai nhiều lần, tải hàng loạt, truy cập bị từ chối lặp lại) → bảng cảnh báo | database-review B17 |
| ADM-3 | `SYSTEM_SETTINGS` cho chính sách mã hóa (phiên bản khóa, chu kỳ xoay vòng), cấu hình sao lưu (chỉ cấu hình/ghi nhận), mặc định Dead Man's Switch | database-review B9 |
| ADM-4 | `INTEGRATION_SETTINGS` (loại, nhà cung cấp, bật/tắt, trạng thái kiểm tra gần nhất; secret nằm trong User Secrets/env) | database-review B18 |
