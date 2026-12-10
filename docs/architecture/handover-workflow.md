# Handover Workflow — DigitalVault

> Trạng thái: **Approved — user chốt 01/12/2026** (Sprint 0). Quyết định đã được user duyệt (01/12/2026): random Executor **khi mở hồ sơ bàn giao nếu Owner chưa chọn** (sửa 03/12/2026, không còn activate); LegalVerifier **do hệ thống phân công**.

**Vị trí trong kiến trúc 3-Layer:** state machine (`HandoverStateMachine`), eligibility rules và random selection nằm ở **BLL** (`Workflow/`, `Rules/`, `Services/`); DAL chỉ cung cấp query (ví dụ danh sách ứng viên đã lọc theo điều kiện), lưu dữ liệu và đảm bảo constraint (filtered unique index, rowversion); API chỉ nhận request và gọi service.

> **Q4 (01/12/2026): tên trạng thái dùng theo DB.** Sơ đồ bên dưới dùng tên blueprint; khi code dùng tên DB theo bảng sau (`HANDOVER_REQUESTS.Status`):
>
> | Blueprint | DB | Ghi chú |
> | --- | --- | --- |
> | PendingExecutorAcceptance | `Pending_Executor` | |
> | CollectingEvidence | `Draft` | |
> | PendingLegalReview | `Pending_Legal` | |
> | AdditionalInfoRequested | `Additional_Info` | |
> | Approved | `Approved` | |
> | Released | `In_Progress` | Đang bàn giao; quyền Beneficiary = `HANDOVER_CASES` của họ |
> | Completed | `Completed` | |
> | Rejected / Cancelled | `Rejected` / `Cancelled` | |
> | *(Executor từ chối)* | `Declined` | |
>
> Q3: Beneficiary bắt buộc có tài khoản — bỏ phần lời mời/liên kết tài khoản trong §8.

## 1. Actors

| Actor | Vai trò trong workflow |
| --- | --- |
| Owner | Chuẩn bị vault (asset, beneficiary, phân bổ), chỉ định Executor (tùy chọn; không có bước kích hoạt vault, vault tạo ra là `Active`), xác nhận còn sống; có thể **halt** case trước khi Approved |
| Executor | Nhận phân công vault; báo tử/mở case; tiếp nhận case do hệ thống mở; **duy nhất** được nộp giấy chứng tử & bằng chứng; gửi thẩm định; hoàn tất |
| LegalVerifier | Được hệ thống phân công; Approve / Reject / Request additional info |
| Beneficiary | Liên kết tài khoản với lời mời; sau Released xem đúng phần được cấp; xác nhận đã nhận |
| Admin | Reassign Executor/Verifier, cancel case (có lý do), cấu hình SLA |
| System | Random Executor/Verifier, proof-of-life job, timeout job, tạo grants, thông báo |

> Lưu ý cho người làm Executor: mở case hoặc chỉ định Executor phải đổi (touch) `ConcurrencyStamp` của vault và kiểm tra `Vault.Status`, để thao tác Owner đồng thời (sửa/đóng vault, thêm asset/phân bổ) xung đột (409) thay vì chạy song song.

## 2. Hai vòng đời liên quan

### 2.1 Executor assignment (cấp vault)

```mermaid
stateDiagram-v2
    [*] --> PendingAcceptance: Owner nominate / System random
    PendingAcceptance --> Active: Executor accept
    PendingAcceptance --> Declined: Executor decline / quá SLA
    Active --> Revoked: Owner thu hồi (vault chưa bàn giao)
    Active --> Replaced: Admin reassign / Executor decline case / mất eligibility
    Active --> Completed: Case Completed
    Declined --> [*]
    Revoked --> [*]
    Replaced --> [*]
    Completed --> [*]
```

Mỗi khi assignment kết thúc mà vault vẫn cần Executor (vault Active hoặc case đang mở) ⇒ hệ thống tạo assignment mới (Owner nominate nếu đã chọn người khác, ngược lại random). Mọi assignment cũ được giữ làm lịch sử.

### 2.2 Handover case (cấp hồ sơ bàn giao)

| Status | Ý nghĩa | Vault.Status |
| --- | --- | --- |
| `PendingExecutorAcceptance` | Case do hệ thống mở (proof-of-life quá hạn), chờ Executor tiếp nhận | UnderHandover |
| `CollectingEvidence` | Executor thu thập giấy chứng tử & bằng chứng | UnderHandover |
| `PendingLegalReview` | Đã nộp, LegalVerifier đang thẩm định | UnderHandover |
| `AdditionalInfoRequested` | Verifier yêu cầu bổ sung | UnderHandover |
| `Approved` | Được duyệt pháp lý (trạng thái tức thời / cooling-off) | UnderHandover |
| `Released` | Đã tạo grants, Beneficiary được truy cập | Released |
| `Completed` | Bàn giao kết thúc | Closed |
| `Rejected` | Thẩm định từ chối (terminal) | Active (trở lại) |
| `Cancelled` | Owner halt / Admin hủy / không thể tiếp tục (terminal) | Active (trở lại) |

## 3. State diagram

```mermaid
stateDiagram-v2
    [*] --> PendingExecutorAcceptance: System mở case (ProofOfLife quá hạn)
    [*] --> CollectingEvidence: Executor báo tử (ExecutorReport)

    PendingExecutorAcceptance --> CollectingEvidence: Executor accept
    PendingExecutorAcceptance --> PendingExecutorAcceptance: Executor decline / quá SLA → random Executor mới
    PendingExecutorAcceptance --> Cancelled: Owner halt / Admin cancel

    CollectingEvidence --> PendingLegalReview: Executor submit (có DeathCertificate) → System phân công Verifier
    CollectingEvidence --> Cancelled: Owner halt / Admin cancel

    PendingLegalReview --> Approved: Verifier approve
    PendingLegalReview --> AdditionalInfoRequested: Verifier request-info
    PendingLegalReview --> Rejected: Verifier reject
    PendingLegalReview --> Cancelled: Owner halt / Admin cancel

    AdditionalInfoRequested --> PendingLegalReview: Executor bổ sung + submit lại
    AdditionalInfoRequested --> Cancelled: Owner halt / Admin cancel

    Approved --> Released: System tạo BeneficiaryAccessGrants (sau cooling-off)
    Approved --> Cancelled: Admin cancel trong cooling-off

    Released --> Completed: Executor gọi complete (thủ công)
    Released --> Cancelled: Admin cancel (revoke grants, sự cố nghiêm trọng)

    Rejected --> [*]
    Cancelled --> [*]
    Completed --> [*]
```

## 4. Executor assignment

### 4.1 Eligibility rules (`ExecutorEligibilityRules`)

Một user **đủ điều kiện** làm Executor cho vault V khi **tất cả** đúng:

1. Có role `Executor`.
2. `Users.Status = Active`, `EmailConfirmed = true`, không đang lockout.
3. Có `ProfessionalProfile` **đã được Admin xác minh** (`VerifiedAt` not null) và `IsAcceptingCases = true`.
4. Không phải Owner của V.
5. Không phải Beneficiary của V (không trùng `LinkedUserId`, không trùng email beneficiary).
6. Số assignment `PendingAcceptance`/`Active` hiện có < `MaxActiveCases` (profile, mặc định từ `Executor.MaxActiveCases`).
7. Chưa từng `Declined`/`Revoked`/`Replaced` với chính vault V (tránh random lại người đã từ chối).

Áp dụng **giống nhau** cho cả nominate của Owner (kiểm tra lại khi PUT) và random. Eligibility được **kiểm tra lại** tại các thời điểm quan trọng (mở case, accept case); mất điều kiện ⇒ Replaced + random người mới.

### 4.2 Owner nominate

`PUT /vaults/{id}/executor` ⇒ kiểm tra eligibility ⇒ tạo assignment `Method=OwnerNominated`, `Status=PendingAcceptance` (assignment hiệu lực cũ ⇒ Revoked) ⇒ notify Executor ⇒ audit `Executor.Nominated`.

### 4.3 System random

Kích hoạt khi: (a) hồ sơ bàn giao được mở mà vault chưa có assignment hiệu lực (vault không còn bước activate, từ 03/12/2026); (b) Executor decline/quá SLA và Owner không chọn người khác trong `Executor.AcceptSlaDays`; (c) Owner thu hồi Executor khi vault Active; (d) case cần Executor mới; (e) Admin reassign không chỉ định người.

Thuật toán (trong transaction `Serializable` hoặc `UPDLOCK` trên vault):

1. Query tập ứng viên thỏa §4.1 (lọc ở DB), sắp theo `UserId` để ổn định.
2. Nếu rỗng ⇒ **không tạo assignment**, ném `BusinessRuleException NO_ELIGIBLE_EXECUTOR` (422), notify Admin + Owner, audit `Executor.RandomAssignmentFailed`. Nếu đang mở hồ sơ ⇒ hồ sơ không mở được qua đường tự động, notify Admin xử lý. Nếu đang thay thế trong case ⇒ case giữ trạng thái hiện tại, Admin xử lý.
3. `index = IRandomProvider.NextInt(0, count)` (CSPRNG `RandomNumberGenerator.GetInt32`), chọn ứng viên.
4. Tạo assignment `Method=SystemRandom`, `CandidatePoolSize=count`, `AssignedByUserId=null`, `Status=PendingAcceptance`.
5. Audit `Executor.RandomAssigned` với `Details = { candidatePoolSize, selectedUserId, trigger }`; notify Executor & Owner.

Không bao giờ chọn từ toàn bộ Users; không tự cấp role Executor cho ai.

## 5. Mở case

| Nguồn | Điều kiện | Trạng thái đầu |
| --- | --- | --- |
| `ExecutorReport` — `POST /executor/assignments/{id}/handover-cases` | Actor là Executor của assignment **Active**; vault `Active`; không có case mở | `CollectingEvidence` (tiếp nhận ngầm) |
| `ProofOfLifeOverdue` — `ProofOfLifeJob` | `now > NextDueAt + GraceDays`, vault `Active`; không có case mở | `PendingExecutorAcceptance`, `ExecutorAcceptDeadline = now + AcceptSlaDays` |
| `AdminOpened` | Admin, có lý do | `PendingExecutorAcceptance` |

Khi mở case (một transaction): tạo HandoverCase + CaseStatusHistory + AuditLog `Handover.Opened`; Vault → `UnderHandover`; notify **Owner (email + in-app)** để Owner có thể halt nếu còn sống, notify Executor. Beneficiary **chưa** được thông báo ở bước này.

Proof-of-life: nhắc trước hạn → `Warning` khi quá `NextDueAt` (nhắc thêm) → `Triggered` khi quá grace ⇒ mở case. Quá hạn **không phải bằng chứng tử vong**, chỉ khởi động quy trình.

## 6. Death certificate submission

Endpoint: `POST /executor/cases/{caseId}/death-certificate` (multipart).

Điều kiện (tất cả, kiểm tra trong service — không dựa vào việc frontend ẩn nút):

1. Actor có role `Executor`.
2. Case tồn tại **và** `case.ExecutorAssignment.ExecutorUserId == actor` **và** assignment `Status = Active` (query scope cả hai ⇒ không thỏa trả 404).
3. Case ở `CollectingEvidence` hoặc `AdditionalInfoRequested` (khác ⇒ 409 `HANDOVER_INVALID_STATE`).
4. File hợp lệ: ≤ 10 MB, PDF/PNG/JPEG, magic bytes khớp.

Xử lý: mã hóa & lưu file → `HandoverDocument(DocumentType=DeathCertificate, UploadedByUserId=actor, ReviewRound=current)`; bản DeathCertificate Active cũ ⇒ `Superseded` → AuditLog `Handover.DeathCertificateUploaded` (documentId, sha256, size) trong cùng transaction.

- **Owner không có endpoint nào** để nộp giấy chứng tử; upload tài liệu asset của Owner không bao giờ được coi là bằng chứng tử vong.
- Lần cố upload trái phép (đúng role Executor nhưng không được giao) ghi audit `Outcome=Denied`.
- Hệ thống không khẳng định tính xác thực của giấy — việc đó thuộc LegalVerifier.

## 7. Legal verification

### 7.1 Submit

`POST /executor/cases/{caseId}/submit` — điều kiện: Executor được giao, case `CollectingEvidence`/`AdditionalInfoRequested`, có **DeathCertificate Active**. Xử lý:

1. Phân công verifier (`LegalVerifierAssignmentService`):
   - Vòng đầu: random CSPRNG trong tập **eligible**: role `LegalVerifier`, Active, không lockout, profile đã xác minh & đang nhận việc, số case `PendingLegalReview` < max, **không** phải Owner/Beneficiary/Executor của vault.
   - Vòng sau (sau AdditionalInfoRequested): giữ verifier cũ nếu còn eligible, ngược lại random.
   - Không có ai ⇒ 422 `NO_ELIGIBLE_LEGAL_VERIFIER`, case giữ nguyên, notify Admin.
2. Tạo `LegalReview(Round = n+1, Decision = Pending)`; case → `PendingLegalReview`; `SubmittedAt`.
3. Audit `Handover.Submitted`, `Legal.VerifierAssigned`; notify verifier.

Executor **không** chọn verifier (giảm nguy cơ thông đồng).

### 7.2 Quyết định

Chỉ verifier được giao của vòng hiện tại, case `PendingLegalReview`. Mỗi quyết định ghi `LegalReview.Decision/Comment/DecidedAt`, CaseStatusHistory, AuditLog, Notification trong **một transaction** với `RowVersion` (hai quyết định đồng thời ⇒ một bên 409).

| Quyết định | Điều kiện | Kết quả |
| --- | --- | --- |
| Approve | Có DeathCertificate Active; vault còn ≥1 asset có allocation Active | → `Approved` → `Released` (xem §8) |
| Request info | `comment` bắt buộc | → `AdditionalInfoRequested`; notify Executor |
| Reject | `comment` bắt buộc | → `Rejected` (terminal); vault → `Active`; assignment Executor giữ Active; notify Executor & Owner. Executor có thể mở case mới khi có bằng chứng mới |

## 8. Release & beneficiary access

`Approved → Released` (System; mặc định ngay trong transaction approve, hoặc sau `Release.CoolingOffHours` nếu cấu hình > 0 — trong cooling-off chỉ Admin cancel được):

1. Với mỗi `AssetAllocation` Active của asset Active trong vault: tạo `BeneficiaryAccessGrant(Status=Granted, UserId=beneficiary.LinkedUserId)`.
2. Vault → `Released`; case `ReleasedAt`.
3. Notify beneficiary (in-app nếu đã liên kết; email cho mọi beneficiary, kể cả chưa liên kết — kèm hướng dẫn đăng ký/đăng nhập để liên kết). Khi beneficiary liên kết sau đó ⇒ cập nhật `grant.UserId`.
4. Audit `Handover.Released`.

Quy tắc truy cập của Beneficiary:

- Chỉ qua `BeneficiaryAccessGrant` với `UserId = actor` và `Status IN (Granted, Received)`.
- Bắt buộc step-up OTP còn hiệu lực (15 phút).
- Chỉ thấy asset của grant đó (secret + tài liệu asset Active); **không** thấy asset khác trong vault, allocation của người khác, hay tài liệu bàn giao (giấy chứng tử).
- Trước `Released` ⇒ không có grant ⇒ không có dữ liệu (danh sách rỗng / 404).
- Mỗi lần xem/tải ⇒ audit (`Beneficiary.AssetViewed`, `Beneficiary.DocumentDownloaded`); lần đầu set `FirstAccessedAt`.
- `POST .../receipt` ⇒ `Received`, `ReceivedAt`.

`Released → Completed`: **chỉ khi Executor được giao gọi `POST /executor/cases/{caseId}/complete`** (ghi chú tùy chọn, tối đa 1000 ký tự) — hệ thống **không tự đóng** khi các Beneficiary xác nhận nhận, vì grant chỉ tồn tại theo từng phân bổ nên "mọi grant Received" không có nghĩa là mọi tài sản đã được bàn giao. Không bắt buộc mọi grant `Received`; khi grant cuối cùng được xác nhận, hệ thống chỉ gửi thông báo (in-app + email) cho Executor để họ cân nhắc complete. Complete: request → `Completed` (+`CompletedAt`), Vault → `Closed`, assignment → `Completed`, ghi status history (ActorRole Executor) + audit `Handover.Completed`/`Vault.Closed` cùng transaction; sai trạng thái (chưa Released, đã Completed...) ⇒ 409 `HANDOVER_INVALID_STATE`; không phải Executor được giao ⇒ 404. Beneficiary vẫn xác nhận nhận được sau Completed. Grants vẫn cho phép đọc sau Completed, **không giới hạn thời gian** cho đến khi Admin revoke (R11).

## 9. Reject / request additional information / cancel

| Tình huống | Ai | Hệ quả |
| --- | --- | --- |
| Request info | Verifier | Executor thêm `AdditionalInformation`/DeathCertificate mới rồi submit lại (Round mới) |
| Reject | Verifier | Case đóng; vault trở lại Active; có thể mở case mới |
| Owner halt | Owner (step-up OTP) | Mọi trạng thái **trước** Approved ⇒ `Cancelled`; ProofOfLife reset về Active; audit + notify Executor/Verifier/Admin |
| Executor decline case | Executor | Assignment `Declined`/`Replaced` ⇒ random Executor mới, case về `PendingExecutorAcceptance` |
| Executor quá SLA | System (`HandoverTimeoutJob`) | Như decline |
| Admin cancel | Admin (lý do bắt buộc) | Bất kỳ trạng thái chưa terminal; nếu đã Released ⇒ grants `Revoked` |

## 10. Audit requirements

- Mỗi transition ⇒ 1 dòng `CaseStatusHistory` (from, to, action, actor, reason) **và** 1 `AuditLog` — cùng transaction với thay đổi trạng thái.
- Bắt buộc audit: tạo/đổi/random assignment (kèm `CandidatePoolSize`), mọi upload/download tài liệu case, mọi quyết định pháp lý, halt/cancel/reassign (kèm lý do), release (số grant tạo), mọi lần Beneficiary xem/tải, xác nhận nhận.
- Hành động bị từ chối quan trọng (upload giấy chứng tử bởi người không được giao, quyết định bởi verifier không được giao) ⇒ audit `Outcome=Denied`.
- Không ghi nội dung file, secret, OTP vào audit; chỉ ID, hash, kích thước, lý do.
- Audit & history append-only; không có API sửa/xóa.

## 11. Quyết định đã chốt (01/12/2026)

1. **Cooling-off** giữa Approved và Released: mặc định **0 giờ** (release ngay trong transaction approve), Admin chỉnh được qua `Release.CoolingOffHours` (R5).
2. Beneficiary truy cập **không giới hạn thời gian** sau `Completed`, đến khi Admin revoke (R11).
3. Tham số mặc định: `Executor.AcceptSlaDays = 7`, `Executor.MaxActiveCases = 10` (R10); ProofOfLife **90 ngày + 30 ngày ân hạn**, chỉ mở hồ sơ, không tự bàn giao (R6).
4. Beneficiary được **mời qua email**, chưa cần tài khoản; khi Released mà chưa liên kết thì nhận email và phải đăng ký/đăng nhập đúng email để liên kết (R3).
5. Owner được **halt** hồ sơ ở mọi trạng thái trước Approved, bắt buộc step-up OTP (R4).
