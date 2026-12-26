# HASEB Distribution Core — starter package

This is a starter implementation package for the internal food distribution system.
It is not production-ready. Build and test it in GitHub Codespaces before operational use.

## Stack
- .NET 10 / ASP.NET Core
- PostgreSQL
- React + TypeScript + Vite
- Docker Compose

## Run in Codespaces or on a machine with Docker
```bash
docker compose up --build
```
Web: http://localhost:5173
API: http://localhost:8080/health

Initial scope: API health endpoint and Persian RTL frontend shell.
The full purchasing, sales, accounting, stock, permissions, audit, and migration workflows
must be implemented and tested in subsequent increments.

## Inventory core stabilization

What changed in this step:

- Database schema is now managed by EF Core migrations
  (`backend/Haseb.Api/Migrations`). The app runs `Database.MigrateAsync()`
  at startup instead of `EnsureCreated` + raw `CREATE TABLE` SQL.
- The initial migration is intentionally idempotent (`IF NOT EXISTS`):
  an existing database created earlier with `EnsureCreated` (tables present,
  no `__EFMigrationsHistory`) is upgraded in place without deleting data.
  It also adds the `IdempotencyKey` column and changes the product foreign
  keys from `ON DELETE CASCADE` to `ON DELETE RESTRICT`.
  Do not edit the initial migration later; add a new migration instead:
  `dotnet-ef migrations add <Name> --project backend/Haseb.Api.csproj --startup-project backend/Haseb.Api.csproj --output-dir Haseb.Api/Migrations --namespace Haseb.Api.Migrations`
- Deleting a product that has stock-movement history (or non-zero stock)
  returns HTTP 409 with a Persian message; deactivate it instead.
  A product with no history can still be deleted.
- Stock movements accept an idempotency key (header `Idempotency-Key` or
  body field `idempotencyKey`). Repeating the same key returns the original
  movement and does not change stock again. Movements for one product are
  serialized inside the transaction with a PostgreSQL advisory lock, so
  simultaneous stock-outs cannot oversell. The frontend sends one stable
  key per submission attempt.
- No default database password: the API fails fast when
  `ConnectionStrings__Default` is missing, and Docker Compose requires
  `POSTGRES_PASSWORD` from `haseb/.env`. Swagger is only enabled in the
  Development environment (Compose defaults `ASPNETCORE_ENVIRONMENT` to
  Development for Codespaces; set it to `Production` when deploying).

### Required .env

Copy `.env.example` to `.env` in this `haseb` folder and set a real password:

```bash
cp .env.example .env
# then edit .env and set POSTGRES_PASSWORD
docker compose up -d --build
```

Important: if you already have a database volume from before, put the
**existing** database password in `.env`. Changing `POSTGRES_PASSWORD`
does not change the password inside an already-initialized PostgreSQL
volume; it only affects a fresh volume.

### Run tests

```bash
# backend tests (SQLite in-memory; advisory lock is PostgreSQL-only and guarded)
dotnet test backend/Haseb.Api.Tests/Haseb.Api.Tests.csproj

# root JS order-engine tests (from repository root)
npm test

# frontend build
cd frontend && npm ci && npm run build
```

CI (`.github/workflows/erp-tests.yml`) runs all three: root JS tests,
backend build + tests, and the frontend build.
