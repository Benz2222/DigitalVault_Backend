# DigitalVault Backend

[![CI/CD](https://github.com/Benz2222/DigitalVault_Backend/actions/workflows/ci-cd.yml/badge.svg)](https://github.com/Benz2222/DigitalVault_Backend/actions/workflows/ci-cd.yml)

ASP.NET Core Web API (.NET 10) + EF Core 10 + PostgreSQL. Architecture: `docs/architecture/`, rules: `CLAUDE.md`.

## Prerequisites

- Docker Desktop (running)
- .NET SDK 10.0.4xx (see `global.json`)

## Quick start

```bash
cp .env.example .env              # dev-only defaults, .env is git-ignored
docker compose up -d db           # local PostgreSQL 17 on localhost:5432
dotnet tool restore               # dotnet-ef
dotnet run --project src/DigitalVault.API
```

In Development the API connects to the local container (`appsettings.Development.json`) and applies migrations on
startup (`Database:MigrateOnStartup`). Startup migration and dev seeding run **only when the database host is local**
(`localhost`, `127.0.0.1`, `::1`, `host.docker.internal`, `db`); against any other host (e.g. Supabase) they are skipped with a
warning, so a plain `dotnet run` cannot touch a shared database. `Database:AllowRemoteStartupMigration=true` opts migration in
for a remote DB; seeding has no override. Health check: `GET /health` (http://localhost:5044 with the default launch profile).

Notes:

- If you set user-secrets for Supabase on this machine, `dotnet run` uses Supabase instead of the local container.
  Go back to local with `dotnet user-secrets clear --project src/DigitalVault.API`.
- If you change `POSTGRES_PORT` in `.env`, also override the connection string port (user-secrets or the
  `ConnectionStrings__Default` environment variable), because `appsettings.Development.json` uses 5432.
- `API_PORT` in `.env` sets the host port of the containerised API (default 8080).

## Auth in development

Endpoints under `/api/v1/auth` (register, verify-email, resend-verification, login, refresh, logout) and `GET /api/v1/me`.
The quick start above needs **no auth setup**:

- Without `Jwt:SigningKey` / `Otp:HashKey` the API generates random per-process keys in Development (it logs a warning, never
  the values), so tokens and pending codes stop working after a restart.
- Without SMTP settings, verification emails are written as text files to `src/DigitalVault.API/App_Data/mail/` (git-ignored; change
  with `Email:DropDirectory`). The file contains the 6-digit code; the application log never does. In the containerised API
  (non-root) the folder is `/tmp/digitalvault-mail`: `docker compose exec api sh -c "cat /tmp/digitalvault-mail/*"`.
- New passwords must be 12-128 characters with at least one letter and one digit (`PasswordPolicy.MinLength`); login accepts any
  length up to 128 so a wrong short password is a normal 401.
- Swagger UI is at `/swagger` (Development, or any environment with `Swagger__Enabled=true`; off by default). Browsers on `http://localhost:5173`, `http://localhost:3000`, `http://localhost:50808`, and `https://digital-vault-psi.vercel.app` are allowed by Development CORS (with `AllowCredentials` for SignalR).

### Handover Conversation Realtime (SignalR)

- **Hub endpoint:** `/hubs/handover-conversation` (`[Authorize(Roles = "Executor,LegalVerifier")]`).
- **Authentication:** pass JWT via `Authorization: Bearer <token>` on negotiate or `?access_token=<token>` query string on WebSocket/SSE upgrades (handled for `/hubs/*`).
- **Client-to-server methods:** `JoinCase(int caseId)` (joins SignalR group `case-{caseId}`; throws `HubException("NOT_FOUND")` or `"FORBIDDEN"` if unauthorized) and `LeaveCase(int caseId)`.
- **Server-to-client events:**
  - `MessageReceived(int caseId, ConversationMessageDto message)` — pushed after `POST /api/v1/handover-cases/{caseId}/conversation/messages`.
  - `MessagesRead(int caseId, { readerId, markedCount, readAt })` — pushed after `POST /api/v1/handover-cases/{caseId}/conversation/read` when `markedCount > 0`.
  - `CaseStatusChanged(int caseId, { status, version })` — pushed whenever the handover case status transitions (`open`, `accept`, `decline`, `submit`, `approve`, `reject`, `request-info`, `release`, `halt`, `complete`, `timeout`).
- **Conversation REST behavior (`EXE-5`):**
  - `POST /api/v1/handover-cases/{caseId}/conversation/messages` accepts either `application/json` (`{ "content": "..." }`) or `multipart/form-data` (`content` + `file`).
  - Writing is allowed in all non-terminal statuses (`Pending_Executor`, `Draft`, `Pending_Legal`, `Additional_Info`, `Approved`, `In_Progress`) and returns `409 CONVERSATION_READ_ONLY` in terminal statuses (`Completed`, `Rejected`, `Declined`, `Cancelled`). Reading messages (`GET`) has no rate limit and remains available in terminal statuses.
- **Vercel / Render deployment note:** Vercel `/api` rewrites do not proxy WebSockets, so production FE should connect SignalR directly to the Render backend origin, and Render must set `Cors__AllowedOrigins__0=https://digital-vault-psi.vercel.app`.

Outside Development the API **refuses to start** unless these are set (user-secrets or environment variables, never committed):
`Jwt__SigningKey` and `Otp__HashKey` (at least 32 bytes each), `Jwt__Issuer`/`Jwt__Audience` (defaults in `appsettings.json`),
`Smtp__Host`, `Smtp__Port`, `Smtp__UserName`, `Smtp__Password`, `Smtp__FromAddress`, and the encryption key
`Encryption__CurrentKekVersion` + `Encryption__Keks__<version>` (base64 of exactly 32 random bytes, e.g. `openssl rand -base64 32`).
Other knobs: `Cors__AllowedOrigins__0`, `RateLimiting__Auth__PermitLimit` / `RateLimiting__Otp__PermitLimit` (defaults 10 and 5 per
minute per IP), `RateLimiting__Sensitive__PermitLimit` (per signed-in user, for password/2FA changes) and
`RateLimiting__Upload__PermitLimit` (per signed-in user, document uploads).

### Forgot password, profile, sessions, 2FA

> **Nhiều dev dùng chung một database (ví dụ Supabase)** phải dùng chung `Encryption:Keks:1` và `Otp:HashKey` qua user-secrets: TOTP secret mã hóa bằng KEK, mã khôi phục và OTP băm bằng `Otp:HashKey`; khác khóa thì secret/mã đã lưu của người khác không đọc/kiểm được. (Development tự sinh khóa ngẫu nhiên riêng cho mỗi máy; chỉ ổn khi mỗi dev dùng DB local riêng.) Developers sharing one database must share both values through user-secrets.

All of these are in the same mail drop folder in Development (reset codes, 2FA codes, notices). `docs/architecture/api-design.md`
has the exact request/response shapes and error codes.

- **2FA (TOTP)**: `POST /me/2fa/totp/setup` returns the secret and an `otpauth://` URI; enter the code from any authenticator
  app at `POST /me/2fa/totp/enable` to get 10 one-time recovery codes. To test without a phone, compute the code from the base32
  secret with any RFC 6238 tool (SHA-1, 6 digits, 30 s). **2FA (email)**: `POST /me/2fa/email/setup`, then `/enable` with the mailed code.
- TOTP secrets are encrypted with the key `Encryption:Keks:<version>`. In Development, when no key is configured, a random key is
  generated once into `src/DigitalVault.API/App_Data/dev-kek.txt` (git-ignored; override with `Encryption:DevKeyFile`) so that
  enrolled authenticators survive restarts. If the file cannot be written an in-memory key is used and TOTP secrets are lost on
  restart. Deleting the file makes existing TOTP secrets unreadable (those users must re-enrol). Never use this key outside Development.
- **Google sign-in**: set `Google__ClientId` (the OAuth *web* client id, not a secret). Without it `POST /auth/google` answers
  503 `GOOGLE_LOGIN_NOT_CONFIGURED` and the rest of the API works. The frontend obtains an ID token (Google Identity Services) and
  posts it as `{ "idToken": "..." }`. Only tokens for that audience, with a verified email, are accepted.
- **VNPay (Premium plan)**: Owners start on the Free plan (1 vault, 50 MB of documents) and can buy Premium (10 vaults, 2 GB, 99.000 VND / 30 days)
  with `POST /api/v1/payments/vnpay`. Set `VnPay__TmnCode` and `VnPay__HashSecret` (sandbox credentials; secrets, use user-secrets or `.env`).
  Without them only creating a payment answers 503 `PAYMENT_NOT_CONFIGURED`. `VnPay__ReturnUrl` is a page of the frontend
  (default `http://localhost:50808/payment/vnpay-return`), which forwards VNPay's query string to `GET /api/v1/payments/vnpay/return` to
  finalize the payment. VNPay's IPN (`/api/v1/payments/vnpay/ipn`) cannot reach `localhost`, so locally the return call does the job.

## Full Docker (API in a container, optional)

```bash
docker compose --profile api up --build   # API on http://localhost:8080
docker compose --profile api down
```

## Tests

```bash
dotnet test        # integration tests start their own PostgreSQL container (Testcontainers); Docker must be running
```

## CI/CD

Workflow: `.github/workflows/ci-cd.yml`.

- `build-test` runs on every push to `main`, `setup/**`, `feature/**` and on tags `v*.*.*`, on pull requests to `main`, and manually (`workflow_dispatch`): restore, build (Release), test (Testcontainers starts PostgreSQL on the runner). Test results (`.trx`) are uploaded as an artifact.
- `docker` runs only after `build-test` succeeds on a push to `main` or a `v*.*.*` tag: builds `src/DigitalVault.API/Dockerfile` and pushes it to GitHub Container Registry as `ghcr.io/<owner-lowercase>/digitalvault-api` with tags `latest` (main), `sha-<short>` and semver (tags). On `main` it then calls the Render deploy hook if the `RENDER_DEPLOY_HOOK_URL` secret is set (see [docs/deployment.md](docs/deployment.md)).

```bash
docker login ghcr.io -u <github-user>      # password: a personal access token with read:packages
docker pull ghcr.io/<owner-lowercase>/digitalvault-api:latest
```

The GHCR package is private by default. If teammates need to pull it, make it public or grant access in GitHub -> Packages -> digitalvault-api -> Package settings.

## Migrations

```bash
dotnet tool run dotnet-ef migrations add <Name> --project src/DigitalVault.DAL
```

The DAL is its own startup project (the API deliberately does not reference EF Core); its design-time factory reads
`ConnectionStrings__Default` and falls back to the local compose database. Production never migrates on
startup (`Database:MigrateOnStartup` is false/absent); apply migrations with `dotnet ef database update` or a script.

## Shared/demo database (Supabase)

Never commit credentials. The Supabase database is **shared by the whole team**, so the API never migrates it on
startup — one person applies migrations by hand.

**1. Create the project (once, by the team lead):** supabase.com → New project → choose a region near Vietnam (e.g.
Singapore) → set a strong database password and keep it in the team's password manager.

**2. Get the connection string:** project → **Connect** → **Session pooler** (port 5432, works on IPv4). Do not use the
transaction pooler (port 6543). Convert it to Npgsql format:

```text
Host=aws-0-<region>.pooler.supabase.com;Port=5432;Database=postgres;Username=postgres.<project-ref>;Password=<password>;SSL Mode=Require
```

**3. Create/update the tables (only the person who owns the migration, after it is merged):**

```bash
dotnet tool run dotnet-ef database update --project src/DigitalVault.DAL --connection "<connection string>"
```

Check in Supabase → Table Editor that the tables and the 5 `ROLES` rows exist.

**4. Point your API at Supabase:**

- `dotnet run` (Development auto-migrates by default — turn it off for Supabase):

  ```bash
  dotnet user-secrets set "ConnectionStrings:Default" "<connection string>" --project src/DigitalVault.API
  dotnet user-secrets set "Database:MigrateOnStartup" "false" --project src/DigitalVault.API
  ```

  Back to the local database: `dotnet user-secrets clear --project src/DigitalVault.API`.
- Containerised API: in `.env` set `API_CONNECTION_STRING=<connection string>` and `API_MIGRATE_ON_STARTUP=false`, then
  `docker compose --profile api up --build`. To keep the same KEK / OTP key across container restarts, also set
  `Encryption__Keks__1` and `Otp__HashKey` in `.env` (passed to the container only when set; never leave them empty).

**Important:** the KEK (`Encryption:Keks:<version>`) also protects asset secrets, uploaded documents and handover instructions,
not just TOTP secrets. Anyone using the shared Supabase database must use the **same KEK** as the server that wrote the data,
otherwise that data cannot be decrypted. For local development use the Docker database. Turn **Supabase's Data API off**
(Project Settings → Data API) so the tables are not exposed over REST.
