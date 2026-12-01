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
startup (`Database:MigrateOnStartup`). Health check: `GET /health` (http://localhost:5044 with the default launch profile).

Notes:

- If you set user-secrets for Supabase on this machine, `dotnet run` uses Supabase instead of the local container.
  Go back to local with `dotnet user-secrets clear --project src/DigitalVault.API`.
- If you change `POSTGRES_PORT` in `.env`, also override the connection string port (user-secrets or the
  `ConnectionStrings__Default` environment variable), because `appsettings.Development.json` uses 5432.
- `API_PORT` in `.env` sets the host port of the containerised API (default 8080).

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
- `docker` runs only after `build-test` succeeds on a push to `main` or a `v*.*.*` tag: builds `src/DigitalVault.API/Dockerfile` and pushes it to GitHub Container Registry as `ghcr.io/<owner-lowercase>/digitalvault-api` with tags `latest` (main), `sha-<short>` and semver (tags). Nothing is deployed to any server yet.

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
  `docker compose --profile api up --build`.
