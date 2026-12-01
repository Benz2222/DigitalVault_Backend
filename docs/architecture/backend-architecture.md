# Backend Architecture — DigitalVault

> Trạng thái: **Approved — user chốt 01/12/2026** (Sprint 0). Blueprint, chưa tạo solution/project.
> Quyết định kiến trúc (user chốt 01/12/2026): **Traditional 3-Layer Architecture** — Presentation (API) → Business Logic (BLL) → Data Access (DAL). Runtime **.NET 10 LTS**, EF Core 10, **PostgreSQL** (Npgsql; chuyển từ SQL Server 01/12/2026 — local Docker + Supabase).

## 1. Lựa chọn kiến trúc

**Traditional 3-Layer Architecture trong một Web API monolith**, 3 project chính + 1 project test. Bên trong mỗi layer, code được nhóm theo module nghiệp vụ (Auth, Vaults, Assets, Handover…).

| Phương án | Ưu | Nhược | Kết luận |
| --- | --- | --- | --- |
| 1 project, thư mục Controllers/Services/Data | Nhanh nhất | Dễ lẫn layer, khó kiểm soát phụ thuộc | Loại |
| **3-Layer API / BLL / DAL** | Quen thuộc, dễ hiểu, phù hợp đồ án, ranh giới rõ, đúng mô hình repo tham khảo | BLL phụ thuộc trực tiếp entity của DAL (chấp nhận được) | **Chọn** |
| Clean Architecture (Domain/Application/Infrastructure) | Domain độc lập hạ tầng | Nhiều project/interface hơn mức cần | Không dùng (user không duyệt) |
| CQRS + MediatR, DDD aggregates | Tách đọc/ghi | Boilerplate lớn | Không dùng |
| Microservices | Scale độc lập | Phức tạp vận hành, transaction phân tán | Không dùng |

Khác biệt chủ động so với repo tham khảo: DAL dùng **EF Core code-first + migrations** (không scaffold DB-first), để constraint/index/concurrency được khai báo và version hóa cùng code.

## 2. Layers và phụ thuộc

```mermaid
flowchart TB
    Client[Frontend / HTTP client] -->|HTTPS + JWT| API

    subgraph API[DigitalVault.API — Presentation Layer]
        CT[Controllers]
        RQ[HTTP-only request models<br/>upload forms, paging query]
        VAL[API validation<br/>FluentValidation validators]
        MW[Middleware & Filters<br/>exception handler, correlation id,<br/>security headers, rate limiting]
        AUTH[AuthN/AuthZ configuration<br/>JWT Bearer, policies]
        SW[Swagger]
        BG[Hosted background jobs]
    end

    subgraph BLL[DigitalVault.BLL — Business Logic Layer]
        SI[Service interfaces]
        SV[Services: Auth, Vault, Asset, Beneficiary,<br/>Executor, Handover, LegalReview, ...]
        DTO[DTOs: service input/output]
        WF[Workflow: HandoverStateMachine]
        RU[Business rules: Allocation, ExecutorEligibility]
        SEC[Security: password, JWT issuing, OTP, TOTP, encryption]
        INT[Integrations: IEmailSender, IGoogleTokenValidator]
        EX[Application exceptions]
    end

    subgraph DAL[DigitalVault.DAL — Data Access Layer]
        EN[Entities + Enums]
        CTX[AppDbContext]
        CFG[EF Core configurations]
        RP[Repositories + IUnitOfWork]
        MG[Migrations + Seed]
        ST[File storage: IFileStorage]
    end

    CT --> SI
    CT --> DTO
    BG --> SI
    SV --> RP
    SV --> ST
    SV --> WF
    SV --> RU
    RP --> CTX
    CTX --> DB[(PostgreSQL)]
    ST --> FS[(Encrypted files)]
```

| Project | Tham chiếu | Không được |
| --- | --- | --- |
| `DigitalVault.API` | BLL | Dùng `AppDbContext`, repository hoặc entity của DAL; chứa business logic |
| `DigitalVault.BLL` | DAL | Phụ thuộc ASP.NET Core MVC/HTTP (`HttpContext`, `IActionResult`) |
| `DigitalVault.DAL` | (EF Core) | Chứa business workflow, quyết định phân quyền, gửi email |
| `DigitalVault.Tests` | API, BLL, DAL | — |

**Giữ API không chạm DAL:** project reference trong .NET mặc định có tính bắc cầu (API "nhìn thấy" type của DAL qua BLL). Có hai cách bảo vệ:
1. Bắt buộc: code review và một **architecture test** trong `DigitalVault.Tests` dùng reflection, kiểm tra không type nào trong assembly API tham chiếu namespace `DigitalVault.DAL`.
2. Tùy chọn (thử ở Sprint 0): đặt `DisableTransitiveProjectReferences=true` trong `DigitalVault.API.csproj` nếu build/run vẫn ổn.

DI: DAL cung cấp `AddDataAccess(connectionString)`, BLL cung cấp `AddBusinessLogic(connectionString)` và gọi `AddDataAccess` bên trong. `Program.cs` của API đọc `ConnectionStrings:Default` (thiếu thì dừng ngay khi khởi động) và chỉ gọi `AddBusinessLogic`, nên API không cần biết đến DAL. Khi BLL cần thêm cấu hình (JWT, SMTP…) sẽ chuyển sang nhận `IConfiguration`.

**Trạng thái (01/12/2026):** đã bật `DisableTransitiveProjectReferences` trong `DigitalVault.API.csproj`; build và chạy `/health` vẫn ổn, `DigitalVault.DAL.dll` vẫn được copy vào output.

## 3. Solution structure (khung đã tạo ở Sprint 0; thư mục nghiệp vụ tạo dần theo sprint)

```
DigitalVault.sln
global.json                       # pin .NET 10 SDK
Directory.Build.props             # net10.0, nullable, implicit usings, analyzers
src/
  DigitalVault.API/               # Presentation Layer
    Controllers/                  # AuthController, MeController, VaultsController, AssetsController,
                                  # BeneficiariesController, BeneficiaryAccessController,
                                  # ExecutorController, LegalController, OwnerController,
                                  # HandoverCasesController, NotificationsController, AdminController
    Models/                       # Model chỉ dành cho HTTP: upload form (IFormFile), paging/filter query
    Validators/                   # FluentValidation cho request (định dạng, độ dài, bắt buộc)
    Filters/                      # ValidationFilter, (tùy chọn) RequireStepUpFilter
    Middleware/                   # CorrelationIdMiddleware, SecurityHeadersMiddleware
    ExceptionHandling/            # GlobalExceptionHandler : IExceptionHandler → ProblemDetails
    Authentication/               # JWT Bearer setup, OnTokenValidated (security stamp check)
    Authorization/                # Policies theo role, CurrentUser (đọc claims → BLL ICurrentUser)
    BackgroundJobs/               # ProofOfLifeJob, HandoverTimeoutJob, EmailDispatchJob
    Swagger/                      # Bearer scheme, chỉ ở Development
    Extensions/                   # Đăng ký pipeline, rate limiter, CORS
    Program.cs
    appsettings.json              # chỉ giá trị mẫu, không secret
  DigitalVault.BLL/               # Business Logic Layer
    Interfaces/                   # IAuthService, IVaultService, IAssetService, IBeneficiaryService,
                                  # IExecutorService, IHandoverService, ILegalReviewService,
                                  # IBeneficiaryAccessService, IProofOfLifeService,
                                  # INotificationService, IAdminService, IAuditService
    Services/                     # Implementation tương ứng, nhóm theo module
    DTOs/                         # Theo module: Auth/, Vaults/, Assets/, Handover/... (request + response)
    Workflow/                     # HandoverStateMachine, CaseTransition
    Rules/                        # AllocationRules, ExecutorEligibilityRules, LegalVerifierEligibilityRules
    Security/                     # PasswordService, TokenService (phát JWT/refresh), OtpService,
                                  # TotpService, EncryptionService (AES-256-GCM envelope), KeyProvider
    Integrations/                 # IEmailSender + SmtpEmailSender/FakeEmailSender,
                                  # IGoogleTokenValidator + GoogleTokenValidator
    Access/                       # Kiểm tra quyền theo resource: VaultAccess, CaseAccess, GrantAccess
    Common/                       # ICurrentUser, IClock, IRandomProvider, PagedResult<T>, Options
    Exceptions/                   # AppException, NotFound, Forbidden, Conflict, BusinessRule, Validation
    Mapping/                      # Extension method entity → DTO (viết tay)
    DependencyInjection.cs        # AddBusinessLogic(...)
  DigitalVault.DAL/               # Data Access Layer
    Entities/                     # User, Role, Vault, DigitalAsset, HandoverCase, ...
    Enums/                        # VaultStatus, HandoverCaseStatus, ...
    Context/                      # AppDbContext (audit timestamps, append-only guard)
    Configurations/               # IEntityTypeConfiguration<T> cho mỗi entity
    Repositories/
      Interfaces/                 # IUserRepository, IVaultRepository, IAssetRepository,
                                  # IBeneficiaryRepository, IExecutorAssignmentRepository,
                                  # IHandoverCaseRepository, INotificationRepository,
                                  # IAuditLogRepository, ISettingsRepository, IUnitOfWork
      Implementations/
    Storage/                      # IFileStorage + LocalEncryptedFileStorage (lưu/đọc blob đã mã hóa)
    Migrations/
    Seed/                         # Roles (không có Staff), SystemSettings mặc định, Admin đầu tiên từ secrets
    DependencyInjection.cs        # AddDataAccess(...)
tests/
  DigitalVault.Tests/
    Unit/                         # BLL: services (repository fake), rules, state machine, security
    Integration/                  # WebApplicationFactory + DB test: API, repository, workflow
    Architecture/                 # API không tham chiếu DAL; Controllers không chứa DbContext
    TestInfrastructure/           # Fake clock/random/email, JWT test helper, DB fixture
```

## 4. Presentation Layer — `DigitalVault.API`

- **Controllers mỏng:** nhận request → validate định dạng → gọi service BLL → trả DTO. Không truy cập `AppDbContext`/repository, không chứa rule nghiệp vụ, không map entity.
- **Request/Response:** controller dùng trực tiếp **DTO của BLL** làm body request và response (user chốt). Thư mục `API/Models` chỉ chứa những gì thuần HTTP mà BLL không nên biết: form multipart (`IFormFile` → controller chuyển thành `Stream` + metadata trước khi gọi BLL), query paging/filter binding.
- **API validation:** FluentValidation trong `API/Validators` kiểm tra hình thức (bắt buộc, độ dài, định dạng email, khoảng giá trị) của DTO trước khi vào service, lỗi trả 400. Validation cần dữ liệu DB nằm ở BLL.
- **Filters/Middleware:** exception handler, correlation id, security headers, rate limiting, validation filter.
- **AuthN/AuthZ configuration:** JWT Bearer, các policy role. API cung cấp `ICurrentUser` (đọc từ claims) cho BLL qua DI. BLL không đọc `HttpContext`.
- **Background jobs:** `BackgroundService` trong API, mỗi vòng tạo scope và gọi service của BLL.
- **Swagger:** chỉ bật ở Development, có Bearer scheme.

## 5. Business Logic Layer — `DigitalVault.BLL`

Mỗi method service ứng với một use case:

1. Nhận DTO đã được validate về hình thức.
2. Lấy actor từ `ICurrentUser` (UserId, roles). **Không bao giờ** lấy actor từ DTO.
3. Load resource qua repository **có scope theo actor** (ví dụ `vaultRepository.GetOwnedAsync(vaultId, ownerId)`), hoặc dùng helper trong `Access/`. Không thấy thì ném `NotFoundException` (→ 404, chống IDOR).
4. Kiểm tra business rule và state transition (`Rules/`, `Workflow/`). Phần validation nghiệp vụ nằm ở đây.
5. Ghi thay đổi qua repository, **AuditLog** và **Notification** rồi commit qua **`ITransactionManager`** (BLL): `SaveChangesAsync` cho thay đổi đơn giản, `ExecuteAsync(operation, isolationLevel)` khi cần transaction tường minh. `ITransactionManager` bọc `IUnitOfWork` của DAL và chuyển lỗi DAL thành `ConflictException` (`CONCURRENCY_CONFLICT`, `DUPLICATE_DATA`), nhờ vậy API không bao giờ thấy type của DAL. Xem §6.1.
6. Map entity → DTO bằng extension method viết tay trong `Mapping/` (không AutoMapper), không bao giờ trả entity, storage key, hash hay secret.

Thành phần chính:

| Thành phần | Nội dung |
| --- | --- |
| `Workflow/HandoverStateMachine` | Bảng `(fromStatus, action) → toStatus` + điều kiện; service gọi `EnsureCanTransition` (xem `handover-workflow.md`) |
| `Rules/ExecutorEligibilityRules` | 7 điều kiện eligibility; dùng chung cho Owner nominate và random |
| `Rules/AllocationRules` | Tổng ≤ 100%, 2 chữ số thập phân, không tự thụ hưởng |
| `Services/ExecutorSelectionService` | Random CSPRNG qua `IRandomProvider`, chỉ trong tập eligible, lưu `CandidatePoolSize` + audit |
| `Security/*` | Hash mật khẩu (`PasswordHasher<T>`), phát JWT/refresh token, OTP, TOTP, mã hóa AES-256-GCM |
| `Integrations/*` | Email, Google ID token validation (dịch vụ ngoài, có bản fake cho test) |
| `Exceptions/*` | Exception nghiệp vụ, API map sang ProblemDetails |

## 6. Data Access Layer — `DigitalVault.DAL`

- **Entities + Enums:** POCO, không chứa business workflow. Chi tiết ở `database-design.md`.
- **`AppDbContext`:** cấu hình qua `IEntityTypeConfiguration<T>` (Fluent API), không dùng Data Annotations. Override `SaveChangesAsync` để tự set `CreatedAt/UpdatedAt` (UTC) và chặn update/delete trên bảng append-only.
- **Repositories:** **mỗi repository một nhóm nghiệp vụ** (không dùng generic `IRepository<T>`). Repository chỉ làm truy cập dữ liệu: query (có tham số scope như `ownerId`/`executorId`), `Add`, cập nhật trạng thái entity đang được track, không quyết định nghiệp vụ. Ví dụ:
  - `IVaultRepository.GetOwnedAsync(vaultId, ownerId)`, `ListByOwnerAsync(ownerId, paging)`.
  - `IExecutorAssignmentRepository.GetEligibleExecutorCandidatesAsync(vaultId, criteria)`: query lọc ở DB, **còn quyết định chọn ai thuộc BLL**.
  - `IHandoverCaseRepository.GetForAssignedExecutorAsync(caseId, executorUserId)`, `GetForAssignedVerifierAsync(...)`.
  - `IBeneficiaryRepository.GetGrantForUserAsync(grantId, userId)`.
- **`IUnitOfWork`:** `SaveChangesAsync`, `ExecuteInTransactionAsync(operation, isolationLevel)`, `HasActiveTransaction`. Các repository dùng chung một `AppDbContext` scoped, nên mỗi request là một unit of work (không chạy song song `Task.WhenAll` trên cùng context). Xem §6.1.
- **File storage:** `IFileStorage` lưu/đọc **blob đã được BLL mã hóa** theo storage key ngẫu nhiên, nằm ngoài web root. DAL không mã hóa và không quyết định ai được đọc.
- **Migrations:** nằm trong DAL; tạo bằng `dotnet ef migrations add <Name> --project src/DigitalVault.DAL --startup-project src/DigitalVault.API`. Không auto-migrate ở Production.
- **Trạng thái Sprint 0:** `AppDbContext` chưa có entity và chưa override `SaveChangesAsync` (timestamps, append-only guard) — làm ở Sprint 1 cùng các entity đầu tiên.

### 6.1 Quản lý database transaction (đã implement ở Sprint 0, có test)

| Thành phần | Vị trí | Trách nhiệm |
| --- | --- | --- |
| `IUnitOfWork` / `UnitOfWork` | `DAL/Transactions` | Mở transaction với isolation level, chạy operation, `SaveChanges`, commit; lỗi thì rollback (lỗi khi rollback không che lỗi gốc) |
| `DataAccessException`, `DataConcurrencyException`, `DataConflictException` | `DAL/Exceptions` | Lỗi DAL không lộ SQL/giá trị: `DbUpdateConcurrencyException` → Concurrency; SQL 2601/2627 → Conflict; lỗi update khác → DataAccess |
| `ITransactionManager` / `TransactionManager` | `BLL/Interfaces`, `BLL/Services/Common` | Điểm vào duy nhất cho service BLL (architecture test bắt buộc: chỉ `TransactionManager` được phụ thuộc `IUnitOfWork`). Chuyển lỗi DAL: Concurrency → `ConflictException` `CONCURRENCY_CONFLICT`; Conflict → `ConflictException` `DUPLICATE_DATA`; lỗi DAL khác → `DataStoreException` `DATA_STORE_ERROR` |
| `GlobalExceptionHandler` | `API/ExceptionHandling` | `AppException` → ProblemDetails 400/403/404/409/422; `BadHttpRequestException` → status của nó (400/413…); `DataStoreException` và lỗi khác → 500 không lộ chi tiết. Production chỉ log tên type + mã lỗi SQL + traceId (không log message có thể chứa dữ liệu) |

Quy tắc dùng:
- **Retry tự động:** `UseNpgsql(... EnableRetryOnFailure(3, 5s))`. Transaction chạy trong execution strategy nên lỗi tạm thời (deadlock `40P01`, serialization failure `40001`) được chạy lại **toàn bộ operation**, change tracker được xóa trước mỗi lần thử lại (đã có test deadlock thật trên PostgreSQL/Testcontainers). Vì vậy operation phải **tự load dữ liệu bên trong** và **không có side effect bên ngoài**.
- **Chỉ lời gọi ngoài cùng dịch exception:** bên trong transaction đang mở (lời gọi lồng nhau hoặc `SaveChangesAsync` trong operation), lỗi EF/SQL đi lên dạng gốc để execution strategy nhận diện lỗi tạm thời; lời gọi ngoài cùng mới chuyển thành exception DAL/BLL.
- **Lồng nhau:** gọi `ExecuteAsync` khi đã có transaction thì operation **tham gia transaction ngoài** (không tạo transaction con, không commit riêng). Isolation bằng hoặc yếu hơn → join; **chặt hơn → `InvalidOperationException`**. Lời gọi ngoài cùng phải chọn isolation chặt nhất cần dùng.
- **Sau khi transaction thất bại** change tracker được reset; commit dùng `acceptAllChangesOnSuccess: false` rồi `AcceptAllChanges()` sau khi commit thành công.
- **Không tự mở transaction bằng `Database.BeginTransaction`** ngoài `IUnitOfWork` (sẽ lỗi khi bật retry strategy).
- `OperationCanceledException` không bị chuyển đổi.
- Isolation mặc định `ReadCommitted` (database bật `READ_COMMITTED_SNAPSHOT`, R8); dùng `Serializable` cho random assignment và các kiểm tra tổng (allocation).

Rủi ro đã chấp nhận / việc để sau:
- **Commit mơ hồ:** nếu chính lệnh commit gặp lỗi tạm thời, server có thể đã commit và retry sẽ chạy operation lần nữa. Ghi quan trọng phải dựa vào unique constraint / idempotency key (không dùng `verifySucceeded` ở MVP).
- **Side effect sau commit** (email OTP, thông báo): chỉ phát ở method use case ngoài cùng sau khi `ExecuteAsync` trả về. Sprint 2 sẽ bổ sung hook "sau khi commit" hoặc đẩy vào hàng đợi `EmailDispatchJob` chỉ sau commit ngoài cùng.

## 7. Dependency injection

| Đăng ký | Lifetime |
| --- | --- |
| `AppDbContext`, repositories, `IUnitOfWork` (DAL), `ITransactionManager` (BLL) | Scoped |
| Services BLL, `ICurrentUser` | Scoped |
| `IClock` (bọc `TimeProvider`), `IRandomProvider`, `EncryptionService`, `KeyProvider`, `IFileStorage` | Singleton (stateless, thread-safe) |
| `IEmailSender`, `IGoogleTokenValidator` | Singleton / HttpClient factory |
| Hosted jobs | Singleton (tự tạo scope mỗi vòng) |

Options pattern + `ValidateOnStart()`: `JwtOptions`, `EncryptionOptions`, `StorageOptions`, `SmtpOptions`, `GoogleAuthOptions`, `RateLimitOptions`, `ProofOfLifeOptions`. App **dừng ngay khi khởi động** nếu thiếu secret bắt buộc.

## 8. Middleware pipeline (thứ tự)

1. `UseExceptionHandler()` với `GlobalExceptionHandler` (ProblemDetails).
2. `UseHsts()` (non-Development) và `UseHttpsRedirection()`.
3. Correlation ID middleware (`X-Correlation-Id` đưa vào log scope và AuditLog).
4. Security headers (`nosniff`, `Referrer-Policy`, `X-Frame-Options: DENY`).
5. `UseCors()` với allowlist từ config.
6. `UseRateLimiter()`.
7. `UseAuthentication()` → `UseAuthorization()`.
8. `MapControllers()`. Swagger chỉ ở Development.

## 9. Authentication & authorization

| Thành phần | Thiết kế | Layer |
| --- | --- | --- |
| Password | `PasswordHasher<User>` (PBKDF2) từ `Microsoft.Extensions.Identity.Core`; policy ≥ 10 ký tự, có chữ & số | BLL/Security |
| Access token | JWT HS256 15 phút; claims `sub`, `email`, `role`, `sstamp`, `jti` | Phát token: BLL; validate: API |
| Refresh token | 256-bit random, lưu SHA-256 hash, 7 ngày, xoay vòng; dùng lại token cũ thì revoke cả family | BLL + DAL |
| Kiểm tra mỗi request | `OnTokenValidated`: user Active, không khóa, `SecurityStamp` khớp (cache ≤ 60s) | API gọi BLL |
| Google | Frontend gửi Google ID token; backend validate chữ ký/`aud`/`iss`/`exp`/`email_verified`; liên kết `ExternalLogin` | BLL/Integrations |
| 2FA | TOTP (secret mã hóa) hoặc Email OTP; login có 2FA trả 202 + `challengeId`; Google không bỏ qua 2FA | BLL |
| OTP | 6 số CSPRNG, lưu hash, 5 phút, tối đa 5 lần thử, dùng 1 lần, cooldown 60s, **lưu DB** | BLL + DAL |
| Step-up | Beneficiary xem tài sản và Owner xem secret cần OTP step-up còn hiệu lực (15 phút) | BLL |
| RBAC | Policies `RequireOwner`, `RequireExecutor`, `RequireLegalVerifier`, `RequireBeneficiary`, `RequireAdmin` | API |
| Resource check | Ownership / executor assignment / verifier assignment / beneficiary grant; sai trả **404** | BLL (`Access/`) + query có scope ở DAL |
| Lockout | Sai 5 lần thì khóa 15 phút; Admin có thể khóa thủ công | BLL |

## 10. Validation

| Loại | Đặt ở | Ví dụ | Lỗi |
| --- | --- | --- | --- |
| API validation (hình thức) | API/Validators (FluentValidation) + ValidationFilter | Email hợp lệ, `name` ≤ 100, `percentage` 0–100 | 400 `ValidationProblemDetails` |
| File upload | API kiểm tra size cơ bản; BLL kiểm tra allowlist + **magic bytes** | ≤ 10 MB, PDF/PNG/JPEG | 413 / 415 |
| Business validation | BLL services/rules | Tổng phân bổ > 100%, Executor không eligible, sai trạng thái case | 422 / 409 |
| Data integrity | DAL (constraint, unique index, ConcurrencyStamp) | Trùng email, 2 case mở cùng vault | 409 |

## 11. Error handling

| Exception (BLL/Exceptions) | HTTP | Ghi chú |
| --- | --- | --- |
| `ValidationException` | 400 | Lỗi theo field |
| (JWT thiếu/sai) | 401 | Authentication handler |
| `ForbiddenException` | 403 | Sai role / thiếu step-up |
| `NotFoundException` | 404 | Không tồn tại **hoặc không thuộc quyền** |
| `ConflictException` | 409 | Sai trạng thái, trùng, concurrency |
| `BusinessRuleException` | 422 | Vi phạm rule nghiệp vụ |
| (Rate limit) | 429 | `Retry-After` |
| `DataStoreException` / khác | 500 | Chỉ trả title chung + `traceId` (và `code: DATA_STORE_ERROR` với lỗi DB); Production chỉ log tên type + mã lỗi SQL; log EF Core `Update`/`Database.Command` tắt ở Production để không ghi giá trị dữ liệu |

ProblemDetails có `type`, `title`, `status`, `traceId` và `code` (mã ổn định cho frontend, ví dụ `HANDOVER_INVALID_STATE`).

## 12. Logging

- Built-in `ILogger` + JSON console; log scope gồm `CorrelationId`, `UserId`.
- **Không log** password, token, OTP, secret, payload asset, nội dung file, connection string; email được che một phần.
- Application log (vận hành) tách biệt với **AuditLog** (nghiệp vụ, lưu DB, append-only, ghi từ BLL trong cùng unit of work).

## 13. Configuration & secrets

- `appsettings.json`: giá trị không nhạy cảm và mẫu rỗng. `appsettings.Development.json`: cấu hình dev, không có secret.
- **User Secrets** (dev) / **Environment variables** (deploy): `ConnectionStrings:Default`, `Jwt:SigningKey`, `Encryption:Keks:{version}`, `Google:ClientId`, `Smtp:*`, `Seed:AdminEmail/AdminPassword`.
- `.gitignore` chặn thư mục storage, `*.pfx`, file cấu hình local.

## 14. Background jobs

| Job (API/BackgroundJobs) | Chu kỳ | Gọi BLL |
| --- | --- | --- |
| `ProofOfLifeJob` | 1 giờ | `IProofOfLifeService.ProcessDueAsync` — nhắc, Warning, mở case khi quá grace |
| `HandoverTimeoutJob` | 1 giờ | `IHandoverService.ProcessExecutorTimeoutsAsync` — reassign khi Executor quá SLA |
| `EmailDispatchJob` | Liên tục (Channel) | Gửi email từ hàng đợi; lỗi thì log và retry có giới hạn |

MVP chạy một instance. Nếu chạy nhiều instance cần thêm khóa DB hoặc scheduler (phase sau).

## 15. Rate limiting (built-in)

| Policy | Áp dụng | Giới hạn gợi ý |
| --- | --- | --- |
| `auth` | login, register, google, refresh, password reset | 10 req/phút/IP |
| `otp` | gửi/verify OTP | 5 req/phút/user hoặc IP |
| `upload` | endpoint upload | 20 req/giờ/user |
| `default` | còn lại | 120 req/phút/user |

## 16. API versioning

URL prefix cố định `/api/v1`, không cài package versioning ở MVP.

## 17. Testing — `DigitalVault.Tests`

| Thư mục | Công cụ | Phạm vi |
| --- | --- | --- |
| `Unit/` | xUnit | Service BLL với repository fake (viết tay), rules, state machine, security (hash/OTP/mã hóa), random với `IRandomProvider` fake |
| `Integration/` | xUnit + `WebApplicationFactory<Program>` + DB test | Gọi HTTP thật qua pipeline; repository/constraint/concurrency trên PostgreSQL (Testcontainers); workflow end-to-end |
| `Architecture/` | xUnit + reflection | API không tham chiếu DAL; controller không inject `AppDbContext`/repository |

DB cho integration test: **PostgreSQL qua Testcontainers** (thay R7 = LocalDB sau khi chuyển provider). Một container `postgres:17` cho cả lần chạy, mỗi test class một database riêng, xóa khi xong; không dùng database dev/dùng chung.

## 18. Package baseline (đã cài: EF Core SqlServer 10.0.15, xUnit, Mvc.Testing 10.0.15; còn lại cài theo sprint)

| Project | Package | Lý do |
| --- | --- | --- |
| API | `Microsoft.AspNetCore.Authentication.JwtBearer` | JWT |
| API | `Swashbuckle.AspNetCore` | Swagger (dev) |
| API | `FluentValidation`, `FluentValidation.DependencyInjectionExtensions` | API validation |
| BLL | `Microsoft.Extensions.Identity.Core` | `PasswordHasher<T>` |
| BLL | `Google.Apis.Auth` | Validate Google ID token |
| BLL | `MailKit` | SMTP |
| BLL | `Otp.NET` *(tùy chọn)* | TOTP, hoặc tự viết theo RFC 6238 |
| DAL | `Npgsql.EntityFrameworkCore.PostgreSQL`, `Microsoft.EntityFrameworkCore.Design` | PostgreSQL, migrations |
| Tests | `Testcontainers.PostgreSql` | Postgres tạm cho integration test |
| Tests | `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `Microsoft.AspNetCore.Mvc.Testing` | Test |

Không dùng (trừ khi user duyệt): Clean Architecture layers, CQRS, MediatR, DDD aggregates, AutoMapper, generic repository, Serilog, microservices.
