# System Overview — DigitalVault / LegacyVault

> Trạng thái: **Approved — user chốt 01/12/2026** (Sprint 0). Tài liệu blueprint, chưa có code.

## 1. Project overview

DigitalVault là hệ thống backend quản lý **tài sản số** (digital assets) và **bàn giao di sản số** cho người thụ hưởng khi chủ sở hữu qua đời. Owner lưu tài sản vào các kho (vault), phân bổ từng tài sản cho người thụ hưởng theo tỷ lệ, chỉ định (hoặc để hệ thống chọn) một Executor. Khi Owner qua đời, Executor nộp giấy chứng tử, LegalVerifier thẩm định, và chỉ sau khi được phê duyệt người thụ hưởng mới truy cập được đúng phần tài sản của mình.

## 2. Problem statement

- Tài sản số (tài khoản ngân hàng online, ví crypto, email, mạng xã hội, cloud, tài liệu, mật khẩu) thường **bị mất** khi chủ sở hữu qua đời vì không ai biết tồn tại hoặc không có quyền truy cập.
- Chia sẻ trước mật khẩu cho người thân thì **mất an toàn** và không kiểm soát được thời điểm sử dụng.
- Cần một bên trung gian đáng tin cậy: lưu trữ mã hóa, chỉ mở khi có **bằng chứng tử vong được thẩm định pháp lý**, có **nhật ký kiểm toán** đầy đủ, và ngăn gian lận (khai tử giả, truy cập trái phép).

## 3. System goals

| # | Goal | Đo lường / tiêu chí |
| --- | --- | --- |
| G1 | Lưu trữ an toàn tài sản số | Dữ liệu nhạy cảm và file được mã hóa AES-256-GCM; không lộ secret qua API/log |
| G2 | Bàn giao có kiểm soát | Không Beneficiary nào truy cập được tài sản trước khi case Approved |
| G3 | Phân quyền chặt chẽ | RBAC + ownership/assignment check trên mọi endpoint; có test IDOR |
| G4 | Truy vết | Mọi hành động quan trọng có AuditLog; lịch sử trạng thái case đầy đủ |
| G5 | Chống gian lận khai tử | Chỉ Executor được giao nộp giấy chứng tử; Owner được cảnh báo và có thể dừng case trước khi Approved; LegalVerifier độc lập |
| G6 | Đơn giản, phù hợp đồ án | Một Web API monolith, layered, ít package, dễ test |

## 4. Scope

### In scope (MVP)

- Đăng ký / đăng nhập email-password, xác minh email bằng OTP, Google login, 2FA (TOTP / Email OTP), JWT + refresh token.
- Profile, đổi mật khẩu, quản lý 2FA và phiên đăng nhập.
- Owner: vault, asset (mã hóa dữ liệu nhạy cảm), tài liệu đính kèm, beneficiary, phân bổ tài sản, chỉ định Executor, proof-of-life (xác nhận còn sống định kỳ).
- Executor: nhận/từ chối phân công, mở case bàn giao (báo tử), nộp giấy chứng tử & bằng chứng, gửi thẩm định, đóng case.
- LegalVerifier: xem hồ sơ được giao, approve / reject / request additional information.
- Beneficiary: liên kết tài khoản với lời mời, step-up OTP, xem/tải tài sản được cấp quyền, xác nhận đã nhận.
- Notifications (in-app + email), Audit log, Admin (user/role/professional accounts, reassign, settings, audit query).
- Bổ sung theo đặc tả đề tài (`docs/requirements/project-requirements.md`, chốt 01/12/2026):
  - Owner: di chúc/giấy tờ sở hữu là loại tài liệu riêng (OWN-4), hướng dẫn bàn giao cho Executor (EXE-2), xem lịch sử truy cập vào kho (OWN-5), chỉ định người thụ hưởng cho cả kho = "nhóm tài sản" (OWN-2).
  - Kênh trao đổi tài liệu Executor ↔ LegalVerifier theo hồ sơ, qua REST (EXE-5).
  - LegalVerifier ký xác nhận điện tử khi duyệt và xác thực chữ ký tài liệu (LEG-2, LEG-3); Beneficiary qua bước KYC (BEN-2); Admin quản lý tích hợp bên thứ ba (ADM-4) — tất cả qua **adapter + bản giả lập**.
  - Admin: cảnh báo truy cập bất thường (ADM-2), cấu hình chính sách mã hóa/sao lưu/Dead Man's Switch (ADM-3), ma trận quyền theo role chỉ đọc (ADM-1).

### Out of scope (giai đoạn này)

- Thanh toán / gói dịch vụ (VNPay, subscription) — repo tham khảo có, **phase sau**.
- Realtime (SignalR) cho kênh trao đổi — làm sau; hiện dùng REST.
- Tích hợp **thật** eKYC, CA chữ ký số, cổng công chứng điện tử, cơ sở dữ liệu hộ tịch, OCR giấy chứng tử (hiện dùng adapter giả lập).
- End-to-end encryption phía client (G1: dùng mã hóa phía server, báo cáo nêu rõ giới hạn); HSM.
- Frontend (repository riêng).

> ✅ **Đã chốt (01/12/2026):** Subscription/Payment **phát triển ở phase sau**. Kênh trao đổi theo hồ sơ (EXE-5) **đã đưa vào scope** dạng REST; realtime làm sau.

## 5. Actors

| Actor | Mô tả | Cách có role |
| --- | --- | --- |
| **Owner** | Chủ tài sản; tạo vault/asset, phân bổ, chỉ định Executor, xác nhận còn sống | Mặc định khi tự đăng ký |
| **Beneficiary** | Người thụ hưởng; chỉ xem phần được phân bổ sau khi case Approved | Được gán khi liên kết tài khoản với lời mời của Owner (một user có thể vừa là Owner vừa là Beneficiary) |
| **Executor** | Người thi hành; tiếp nhận hồ sơ, nộp giấy chứng tử, điều phối bàn giao | Admin tạo/cấp role + hồ sơ nghề nghiệp |
| **LegalVerifier** | Người thẩm định pháp lý độc lập; quyết định approve/reject/yêu cầu bổ sung | Admin tạo/cấp role |
| **Admin** | Quản trị hệ thống: user, role, reassign, cấu hình, audit | Seed / Admin khác cấp |
| **System** (actor kỹ thuật) | Background jobs: proof-of-life, random Executor, gửi email, timeout | — |
| **Google** (hệ thống ngoài) | OIDC identity provider | — |
| **SMTP** (hệ thống ngoài) | Gửi email OTP / thông báo | — |

**Không có role Staff.**

## 6. Technology stack

| Layer | Công nghệ | Lý do |
| --- | --- | --- |
| Runtime | .NET 10 LTS | LTS hiện hành; built-in rate limiting, `IExceptionHandler`, `TimeProvider`. Thay .NET 8 (đã hết hỗ trợ 10/11/2026) |
| API | ASP.NET Core Web API (controllers) | Quen thuộc, dễ tổ chức theo module, Swagger tốt |
| Data | EF Core 10 + SQL Server | Yêu cầu đề tài; migrations, concurrency token `rowversion`, filtered unique index |
| Auth | JWT Bearer, refresh token (DB), Google ID token, TOTP/Email OTP | Stateless API cho SPA/mobile |
| Kiến trúc | Traditional 3-Layer: API → BLL → DAL | Xem §8 và `backend-architecture.md` |
| Validation | FluentValidation (API, kiểm tra hình thức) + business validation trong BLL | Rule rõ ràng, dễ unit test |
| Crypto | `System.Security.Cryptography` (AesGcm, RandomNumberGenerator, HMAC) | Built-in, không cần thư viện ngoài |
| Storage file | Local file system (abstraction `IFileStorage`) | Đơn giản cho đồ án, thay được bằng Azure Blob/S3 |
| Email | SMTP qua `IEmailSender` (MailKit) | Đơn giản; dev dùng fake sender |
| Test | xUnit + WebApplicationFactory + SQL Server test DB | Test API thật end-to-end |

> ✅ **Đã chốt (01/12/2026) — phiên bản .NET:** đề tài ban đầu ghi .NET 8, nhưng .NET 8 đã hết hỗ trợ ngày 10/11/2026 (không còn bản vá bảo mật). User chọn **.NET 10 LTS + EF Core 10**. Kiến trúc không phụ thuộc phiên bản.

## 7. System context

```mermaid
flowchart LR
    subgraph Users
        O[Owner]
        B[Beneficiary]
        E[Executor]
        L[LegalVerifier]
        A[Admin]
    end

    FE[Frontend SPA<br/>repo riêng]
    API[DigitalVault Backend<br/>ASP.NET Core Web API]
    DB[(SQL Server)]
    FS[(Encrypted File Storage)]
    G[Google OIDC]
    M[SMTP Server]
    KS[Secrets store<br/>User Secrets / Env vars]

    O & B & E & L & A --> FE
    FE -- HTTPS + JWT --> API
    FE -- Google Sign-In --> G
    API -- validate ID token / JWKS --> G
    API --> DB
    API --> FS
    API -- OTP & notifications --> M
    API -. reads secrets/KEK .-> KS
```

## 8. High-level architecture — Traditional 3-Layer

```mermaid
flowchart TB
    Client[Frontend SPA] -->|HTTPS + JWT| C

    subgraph API[DigitalVault.API — Presentation Layer]
        C[Controllers by module]
        MW[Middleware & Filters:<br/>exception handler, correlation id,<br/>rate limiting, validation]
        AU[JWT Bearer + role policies]
        BG[Background jobs:<br/>ProofOfLife, HandoverTimeout, EmailDispatch]
    end

    subgraph BLL[DigitalVault.BLL — Business Logic Layer]
        S[Services + interfaces]
        D[DTOs]
        WF[HandoverStateMachine + business rules]
        AC[Resource access checks<br/>ownership / assignment / grant]
        SEC[Security: password, JWT issuing,<br/>OTP, TOTP, AES-GCM encryption]
        INT[Integrations: Email, Google ID token]
    end

    subgraph DAL[DigitalVault.DAL — Data Access Layer]
        R[Repositories + IUnitOfWork]
        CTX[AppDbContext + EF configurations]
        EN[Entities + Enums]
        MG[Migrations + Seed]
        FST[File storage]
    end

    C --> S
    BG --> S
    S --> WF
    S --> AC
    S --> SEC
    S --> INT
    S --> R
    S --> FST
    R --> CTX
    CTX --> DB[(SQL Server)]
    FST --> FS[(Encrypted files)]
    INT --> EXT[Google / SMTP]
```

Phụ thuộc một chiều: **API → BLL → DAL**. API không truy cập `AppDbContext`/repository; controller không chứa business logic; DAL không chứa business workflow. Chi tiết ở `backend-architecture.md`.

Luồng request điển hình: `Client → Middleware (auth, rate limit) → Controller (API validation) → BLL Service (lấy actor từ JWT, kiểm tra quyền trên resource, business rules, audit) → Repository/UnitOfWork (DAL) → SQL Server → DTO → Client`.

## 9. Architectural decisions (ADR tóm tắt)

| ID | Quyết định | Lý do | Phương án bị loại |
| --- | --- | --- | --- |
| ADR-01 | **Monolith, Traditional 3-Layer** (API / BLL / DAL) — user chốt 01/12/2026 | Quen thuộc, ranh giới rõ, phù hợp quy mô đồ án, tương tự repo tham khảo | Clean Architecture, CQRS/MediatR, DDD, microservices (không cần thiết, chưa được duyệt) |
| ADR-02 | **EF Core code-first + Fluent API + migrations** | Schema được version hóa cùng code, constraint/index khai báo rõ | DB-first scaffold (repo tham khảo phải workaround partial class, không thêm cột được) |
| ADR-03 | **Repository theo nhóm nghiệp vụ + `IUnitOfWork`** trong DAL | BLL không chạm DbContext; query có tham số scope (ownerId/executorId) hỗ trợ chống IDOR; không cần bọc mọi entity | Generic `IRepository<T>`; BLL dùng DbContext trực tiếp |
| ADR-04 | **GUID primary key** (sequential do EF sinh) | Không đoán được ID → giảm enumeration (vẫn phải check quyền) | int identity |
| ADR-05 | **JWT access 15 phút + refresh token xoay vòng lưu hash trong DB** | Logout/revoke thật được, phát hiện token reuse | JWT dài hạn không revoke (giới hạn của repo tham khảo) |
| ADR-06 | **OTP/challenge lưu DB (hash)** | Chạy được nhiều instance, restart không mất | Lưu memory (giới hạn repo tham khảo) |
| ADR-07 | **Google login bằng ID token** frontend gửi lên, backend validate | Không cần cookie/redirect phía backend, hợp SPA | Server-side OIDC redirect + cookie tạm |
| ADR-08 | **Envelope encryption AES-256-GCM**: DEK **theo tài sản** (`ENCRYPTION_KEYS`, user chốt 01/12/2026), KEK trong secrets; dữ liệu cấp kho (hướng dẫn bàn giao) dùng khóa hệ thống | Xoay KEK không cần mã hóa lại toàn bộ dữ liệu | Mã hóa bằng 1 key cố định; không mã hóa |
| ADR-09 | **Handover state machine tập trung trong BLL (`Workflow/`)** + bảng `CaseStatusHistory` | Một nơi định nghĩa transition hợp lệ, dễ test, audit được | Cập nhật status rải rác trong service |
| ADR-10 | **BeneficiaryAccessGrant** là nguồn quyền duy nhất cho Beneficiary | Kiểm tra quyền đơn giản, rõ ràng, audit được | Suy ra quyền từ status case + allocation mỗi lần |
| ADR-11 | **Executor random bằng CSPRNG trong tập eligible**, lưu pool size + method | Công bằng, không đoán được, kiểm toán được | `Random` thường; chọn người đầu danh sách |
| ADR-12 | **LegalVerifier do hệ thống phân công** (random eligible, không xung đột lợi ích) | Executor không tự chọn người thẩm định → giảm thông đồng | Executor tự chọn verifier (repo tham khảo) |
| ADR-13 | **Proof-of-life (dead man's switch) chỉ cảnh báo/mở case**, không tự Approve | Thiếu điểm danh không phải bằng chứng tử vong; vẫn phải có giấy chứng tử + thẩm định | Tự động bàn giao khi quá hạn |
| ADR-14 | Built-in: rate limiting, ProblemDetails, `ILogger`, `TimeProvider` | Ít package, đủ dùng | Serilog, Polly, MediatR, AutoMapper (chưa cần) |
| ADR-15 | **DTO đặt ở BLL**, API dùng lại làm request/response; API chỉ giữ model thuần HTTP (upload form, paging query) — user chốt 01/12/2026 | Service nhận/trả DTO mà không phụ thuộc HTTP; tránh mapping 2 lần | Hai lớp DTO (API + BLL) có mapping |

Toàn bộ quyết định (D1–D6, R1–R12) đã được user chốt ngày 01/12/2026, tổng hợp ở cuối `implementation-roadmap.md`.
