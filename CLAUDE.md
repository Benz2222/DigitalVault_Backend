# CLAUDE.md — DigitalVault Backend

File này là "luật chơi" cho Claude Code và mọi subagent trong repository này. Đọc toàn bộ trước khi làm bất kỳ task nào.

## 1. Project context

- **Tên dự án:** DigitalVault (tên nghiệp vụ: LegacyVault) — Backend.
- **Mục tiêu:** Cho phép chủ sở hữu (Owner) lưu trữ an toàn tài sản số (tài khoản, ví crypto, tài liệu, thông tin đăng nhập...), phân bổ cho người thụ hưởng (Beneficiary), và bàn giao có kiểm soát sau khi Owner qua đời: Executor nộp giấy chứng tử → LegalVerifier thẩm định → hệ thống mở quyền truy cập đúng phần tài sản đã phân bổ.
- **Giai đoạn hiện tại:** Sprint 2 đang làm dở — đã có blueprint, khung solution 3-Layer (.NET 10), hạ tầng transaction có test và **Auth đầy đủ** (đăng ký, xác minh email, đăng nhập, refresh/logout, quên/đặt lại mật khẩu, profile, đổi/đặt mật khẩu, phiên đăng nhập, 2FA TOTP/Email + mã khôi phục, Google login; có cả `GET /me/activity`) và **Owner đợt 1+2+3+4** (vault CRUD, asset CRUD + secret mã hóa, phân bổ: tạo/liệt kê/sửa/thu hồi/phân bổ cả kho; tài liệu đính kèm asset mã hóa lưu trong bảng `STORED_FILES`; hướng dẫn bàn giao của vault/asset; vault tạo ra là Active, không có activate). Đợt 4: proof-of-life (xem/xác nhận/cài đặt), `/me/activity`, access-log của vault, xem executor của vault, danh sách handover case của Owner (chỉ đọc bảng executor/handover). Đã có thêm (09/12/2026): workflow Executor/LegalVerifier/handover và module Admin (đồng đội làm), **gói dịch vụ + thanh toán VNPay** cho Owner (gói Free 1 kho/50 MB, Premium 10 kho/2 GB; migration `AddVnPaySubscriptions`). Email gửi qua Brevo (SMTP cổng 2525). Xem `docs/architecture/implementation-roadmap.md` để biết sprint đang chạy.
- **Tài liệu kiến trúc (baseline đã/đang được duyệt):** `docs/architecture/`
  - `system-overview.md`, `backend-architecture.md`, `database-design.md`, `api-design.md`, `handover-workflow.md`, `implementation-roadmap.md`.
- **Đặc tả đề tài (nguồn yêu cầu gốc):** `docs/requirements/project-requirements.md` — mã yêu cầu OWN/EXE/BEN/LEG/ADM, bảng đối chiếu và quyết định G1–G5. Mọi thiết kế/feature phải truy ngược về mã yêu cầu ở đây.
- **Repository tham khảo nghiệp vụ:** `AnNguyenDinhGit/digital-vault-backend` — chỉ dùng để hiểu nghiệp vụ, **không copy code**.

### Technology stack

| Thành phần | Lựa chọn |
| --- | --- |
| Ngôn ngữ / runtime | C#, .NET 10 (LTS) — user chốt 01/12/2026 thay cho .NET 8 (đã hết hỗ trợ 10/11/2026) |
| Web | ASP.NET Core Web API (controllers), REST/JSON, prefix `/api/v1` |
| ORM / DB | Entity Framework Core 10 (code-first, Fluent API, migrations), **PostgreSQL** (Npgsql) — local trong Docker, Supabase cho môi trường chung |
| Auth | JWT Bearer (access token ngắn hạn) + refresh token xoay vòng, Google OIDC (ID token), 2FA (TOTP / Email OTP) |
| Validation | FluentValidation ở API (hình thức) + business validation ở BLL |
| Docs API | Swagger / OpenAPI (Swashbuckle) — bật ở Development, hoặc khi `Swagger__Enabled=true` (mặc định tắt) |
| Test | xUnit, `WebApplicationFactory`, DB test cô lập |

Danh sách package chính thức nằm trong `docs/architecture/backend-architecture.md`. Không thêm package ngoài danh sách khi chưa được duyệt.

### Architecture (tóm tắt)

**Traditional 3-Layer Architecture** (user chốt 01/12/2026), phụ thuộc một chiều:

```
DigitalVault.API (Presentation)  →  DigitalVault.BLL (Business Logic)  →  DigitalVault.DAL (Data Access)  →  PostgreSQL
```

- `src/DigitalVault.API`: controllers, model thuần HTTP (upload form, paging query), middleware, filters, API validation (FluentValidation), Swagger, cấu hình JWT/policies, background jobs. **Không chứa business logic, không truy cập `AppDbContext`/repository/entity.**
- `src/DigitalVault.BLL`: service interfaces + services, **DTOs (request/response, API dùng lại)**, business rules, business validation, workflow (`HandoverStateMachine`), kiểm tra quyền theo resource, security (password, JWT issuing, OTP, TOTP, mã hóa), integrations (email, Google), application exceptions, mapping entity → DTO.
- `src/DigitalVault.DAL`: entities, enums, `AppDbContext`, EF Core configurations, repositories theo nhóm nghiệp vụ + `IUnitOfWork`, file storage, migrations, seed. **Không chứa business workflow.**
- `tests/DigitalVault.Tests`: `Unit/` (BLL), `Integration/` (API + database workflows), `Architecture/` (API không tham chiếu DAL).
- DI: DAL có `AddDataAccess(connectionString)`, BLL có `AddBusinessLogic(connectionString)` gọi `AddDataAccess`; `Program.cs` chỉ gọi `AddBusinessLogic`.
- Transaction: service BLL dùng **`ITransactionManager`** (bọc `IUnitOfWork` của DAL, chuyển lỗi DAL → `ConflictException`). Operation trong transaction phải chạy lại được (có retry) và không gửi email/side effect bên ngoài. Chi tiết: `docs/architecture/backend-architecture.md` §6.1.
- **Không đưa vào** Clean Architecture, CQRS, MediatR, DDD layers, microservices hay abstraction không cần thiết nếu user chưa duyệt.

Chi tiết và lý do lựa chọn: `docs/architecture/backend-architecture.md`.

### Database (scaffold từ DB thật — 01/12/2026)

- Entity và `AppDbContext` được scaffold **một lần** từ `DigitalVaultDB` (`.\SQLEXPRESS`) làm điểm khởi đầu; từ 01/12/2026 **model EF trong `src/DigitalVault.DAL` là nguồn chuẩn (code-first)** — sửa trực tiếp entity/`AppDbContext.cs`, **không scaffold lại**. Thay đổi nền tảng đã duyệt: `docs/database/foundation-model-changes.md`.
- Bảng `DIGITAL_VAULTS` → class **`Vault`** (trùng namespace `DigitalVault`).
- Status/type là **enum trong `DAL/Enums`**, tên member = đúng chuỗi DB (`Pending_Legal`), lưu dạng string + CHECK. DTO của BLL trả `string`, không lộ enum DAL ra API.
- Concurrency: `Guid ConcurrencyStamp` do app sinh (portable). **Không dùng `ExecuteUpdate`/`ExecuteDelete`/raw SQL** trên entity có stamp hoặc append-only (bỏ qua hook). SQL đặc thù provider chỉ nằm trong `Context/SqlDialect.cs`.
- **Entity nào dùng trong luồng nào:** `docs/database/entity-flow-map.md` — đọc trước khi làm một luồng, cập nhật khi đổi schema/luồng.
- **Đánh giá schema và việc cần sửa:** `docs/database/database-review.md`.
- Đã chốt (Q1–Q5, `docs/database/database-review.md` §6): schema là **file trong dự án** (EF migrations trong `src/DigitalVault.DAL/Migrations`); khóa `int`; Beneficiary bắt buộc có tài khoản; tên status theo DB. Đã chuyển sang **PostgreSQL** (01/12/2026): mỗi dev chạy Postgres local bằng `docker compose`, Supabase dùng cho môi trường chung qua connection string. DB SQL Server cũ (`DigitalVaultDB`) chỉ còn để tham khảo.
- Đổi schema = sửa model rồi tạo migration mới (lệnh ở §5); **không sửa migration đã chia sẻ cho team**.

## 2. Coding conventions

- File-scoped namespaces, nullable reference types bật, implicit usings bật, 4 spaces.
- PascalCase cho type/method/property; camelCase cho local/parameter; `_camelCase` cho private field.
- Async toàn bộ I/O, hậu tố `Async`, truyền `CancellationToken` xuyên suốt các layer.
- Controller mỏng: nhận request → gọi service → trả DTO. Không trả EF entity ra API.
- Một use case = một method service rõ ràng; trả kết quả hoặc ném exception nghiệp vụ đã định nghĩa (`ValidationException`, `NotFoundException`, `ForbiddenException`, `ConflictException`, `BusinessRuleException`, `DataStoreException`) → middleware map sang ProblemDetails.
- BLL truy cập dữ liệu **chỉ qua repository của DAL** (theo nhóm nghiệp vụ, không dùng generic `IRepository<T>`) và commit qua `ITransactionManager` (bọc `IUnitOfWork`). Query load resource cho user phải nhận tham số scope (`ownerId`, `executorUserId`, `userId`...). Repository không quyết định nghiệp vụ.
- Controller dùng DTO của BLL làm request/response; không trả entity của DAL ra API.
- Mọi thời gian lưu UTC (`DateTime` UTC qua `IClock`); không gọi `DateTime.Now` trực tiếp trong business logic. `IClock` (BLL) và hook của `AppDbContext` (DAL) dùng **chung một `TimeProvider`** đăng ký trong DI.
- Trong LINQ query, **luôn truyền `now` từ `IClock` dưới dạng biến** — không viết `DateTime.Now`/`DateTime.UtcNow` trực tiếp trong biểu thức (EF dịch thành `GETDATE()` theo giờ server, sai múi giờ). Writing `DateTime` kiểu Local vào DB sẽ bị từ chối.
- Thuộc tính enum "loại/cách" (`DocumentType`, `AssignmentMethod`, `RequestType`) là `required` — luôn set tường minh. Hook từ chối insert khi `DateTime`/`Guid` bắt buộc chưa set.
- `Description`, `AssetName`, `VaultName` là văn bản thường (không mã hóa) — validate/UI phải nhắc không nhập bí mật; bí mật đi vào `EncryptedPayload`.
- Mọi quyết định ngẫu nhiên dùng `IRandomProvider` (CSPRNG trong production, có thể inject khi test).
- Enum lưu dạng string trong DB (value conversion), độ dài cố định.
- Tên DB: theo DB hiện có (`UPPER_SNAKE`, khóa `int IDENTITY` dạng `<Entity>Id`), tên status theo DB (`Pending_Legal`…).
- Không reformat code không liên quan đến task.

## 3. Security principles (bắt buộc)

1. **Actor lấy từ JWT**, không bao giờ từ body/query/route (`UserId`, `OwnerId`, `UploadedBy`... do client gửi đều bị bỏ qua).
2. **RBAC + resource check**: mọi endpoint kiểm tra role **và** quyền trên resource (ownership / executor assignment / legal assignment / beneficiary grant). Query luôn được scope theo actor → chống IDOR. Resource không thuộc quyền trả **404**.
3. Không có role **Staff**. Roles hợp lệ: `Owner`, `Executor`, `LegalVerifier`, `Beneficiary`, `Admin`. Role do server gán, không nhận từ client khi đăng ký.
4. **Executor**: Owner có thể mời một user bất kỳ qua email (role `Executor` do server thêm khi người đó chấp nhận) hoặc chọn một chuyên gia Executor đã được Admin xác minh; hệ thống chỉ random khi mở case mà vault chưa có Executor (và khi thay Executor trong case), **chỉ trong tập chuyên gia Executor đã xác minh và đủ điều kiện** (CSPRNG). Assignment được lưu và audit; token lời mời chỉ lưu hash, không log/audit/trả qua API.
5. **Death certificate**: chỉ Executor được giao (assignment Active, đúng case) mới upload được; Owner không có endpoint upload; mọi upload được audit.
6. **Beneficiary**: chỉ truy cập sau khi case **Approved** và chỉ phần tài sản có grant cho chính họ; yêu cầu step-up OTP.
7. Mật khẩu hash bằng `PasswordHasher<T>` (PBKDF2); OTP/refresh token chỉ lưu **hash**; TOTP secret lưu **mã hóa**.
8. Dữ liệu nhạy cảm của asset và file upload được **mã hóa AES-256-GCM (envelope encryption)** trước khi lưu.
9. **Secrets** (JWT key, connection string, KEK, Google client secret, SMTP) chỉ nằm trong User Secrets / environment variables — **không commit**. `appsettings.json` chỉ chứa giá trị mẫu rỗng.
10. Không log hoặc trả về: password/hash, token, OTP, secret, nội dung asset đã giải mã, đường dẫn storage, stack trace (ngoài Development).
11. Upload: giới hạn kích thước, allowlist MIME + kiểm tra magic bytes, tên file ngẫu nhiên, lưu ngoài web root, hash SHA-256.
12. Rate limiting cho auth/OTP/upload. Lỗi trả ProblemDetails chuẩn, không lộ thông tin nội bộ.
13. Mọi hành động thay đổi trạng thái quan trọng ghi **AuditLog trong cùng transaction**. AuditLog append-only.

## 4. Subagent workflow

Main Claude đóng vai trò **Tech Lead** và chịu trách nhiệm cuối cùng về kết quả.

### Agents (`.claude/agents/`)

| Agent | Dùng khi | Quyền |
| --- | --- | --- |
| `architect` | Phân tích requirement, thiết kế feature/module/API, lập plan, chia task | Read-only |
| `database-designer` | Thiết kế/review schema, constraint, index, migration strategy, concurrency | Read-only |
| `backend-dev` | Implement task đã được duyệt (code + test của phần đó) | Read/Write/Bash |
| `tester` | Acceptance criteria, test strategy, viết/chạy test | Chỉ sửa `tests/**` |
| `code-reviewer` | Review diff: bug, security, IDOR, integrity, performance, thiếu test | Read-only |

### Quy tắc delegation

- Architecture / feature planning → `architect`.
- Database design → `database-designer`.
- Backend implementation → `backend-dev`.
- Testing → `tester`.
- Code review → `code-reviewer`.

**Mặc định (user chốt 01/12/2026): workflow nhẹ.** User kêu code (ví dụ "code API X") → **chỉ giao subagent `backend-dev`**: code chức năng + test đơn giản (build, vài test cơ bản). Main Claude giao việc, kiểm tra build/test và báo cáo. **Không gọi** `architect`, `database-designer`, `tester`, `code-reviewer` trừ khi user kêu đúng việc đó (test → `tester`, review → `code-reviewer`, thiết kế/phân tích → `architect`/`database-designer`).

- **Test kỹ (`tester`) và review (`code-reviewer`) chỉ chạy khi user kêu** — thường trước khi push.
- **Phải nhắc user:** khi xong một phần đáng kể (đụng auth/security/workflow/schema hoặc một chức năng hoàn chỉnh) hoặc khi user nhắc commit/push mà phần đó chưa test kỹ/review, nhắc một câu: "Có muốn chạy test kỹ + review trước khi commit/push không?".
- Chỉ code khi user ra lệnh cho đúng bước đó; không tự sang sprint/chức năng mới.

**Quy trình đầy đủ** (chỉ khi user yêu cầu, hoặc thay đổi rất lớn và đã hỏi user):

1. `architect` phân tích và đề xuất plan (gọi thêm `database-designer` nếu đụng schema).
2. Main Claude review plan, chia task, **xác định file ownership** cho từng task.
3. Delegate các phần độc lập; phần phụ thuộc chạy tuần tự.
4. `backend-dev` implement.
5. `tester` viết/chạy test theo acceptance criteria.
6. `code-reviewer` review diff.
7. Main Claude tích hợp, chạy `dotnet build` + `dotnet test`, verify và báo cáo trung thực.

### Ràng buộc

- **Không cho nhiều agent chỉnh sửa cùng một file đồng thời.** Mỗi task ghi rõ danh sách file mà agent đó sở hữu.
- Không bật/không dùng Agent Teams (experimental).
- Agent không được tự thay đổi architecture; đề xuất thay đổi phải qua Tech Lead và user duyệt, sau đó cập nhật `docs/architecture/`.
- **Không commit hoặc push nếu user chưa yêu cầu.**
- Không tạo migration / đụng database thật nếu task không yêu cầu rõ ràng.
- Không xóa hoặc ghi đè file hiện có khi chưa kiểm tra nội dung và báo cáo.

## 5. Build & test

Hướng dẫn đầy đủ cho đồng đội: `README.md`. Tóm tắt:

- **Yêu cầu:** Docker Desktop đang chạy; .NET SDK 10.0.4xx (pin trong `global.json`). Trên máy hiện tại SDK nằm ở `D:\DevTools\dotnet` (dời khỏi ổ C 01/12/2026), không có trên PATH mặc định; NuGet cache ở `D:\DevCache\nuget\packages` (biến user `NUGET_PACKAGES`):

```bash
export PATH="/d/DevTools/dotnet:$PATH"; export DOTNET_ROOT="D:/DevTools/dotnet"   # Git Bash
```

- **Chạy dev:** `cp .env.example .env` → `docker compose up -d db` → `dotnet tool restore` → `dotnet run --project src/DigitalVault.API` (Development tự apply migration; connection string Postgres local nằm trong `appsettings.Development.json` — chỉ là credential của container dev, không phải secret).
- **Chạy cả API trong Docker:** `docker compose --profile api up --build` (cổng 8080).
- **Test:** `dotnet test` — dùng **Testcontainers** (tự bật container `postgres:17` tạm, mỗi test class một database riêng, xóa sau khi chạy). Cần Docker đang chạy.
  - Test host/API không được dựa vào user-secrets của Development — dùng override `ConfigureAppConfiguration`/`UseSetting` (đã được tôn trọng) và không bao giờ trỏ test vào DB thật.
- **Migration mới:** `dotnet tool run dotnet-ef migrations add <Name> --project src/DigitalVault.DAL` (DAL có design-time factory; không thêm `--startup-project` vì API không được tham chiếu EF Design).
- **Supabase / DB thật:** credential chỉ đặt trong `.env` (cho compose) hoặc `dotnet user-secrets set "ConnectionStrings:Default" "<conn>" --project src/DigitalVault.API` — **không commit**.

```bash
dotnet build
dotnet test
```

Báo cáo kết quả thực tế của các lệnh; nếu fail thì đưa output, không che giấu.
