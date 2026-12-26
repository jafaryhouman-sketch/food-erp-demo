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

## Warehouse / batch model — Phase 1 (structure and data migration)

Design: `docs/design/multi-warehouse-batch-expiry-fa.md` (approved decisions:
batch optional per product with food defaulting to batch-tracked, expiry
required for batch-tracked products, 48-hour configurable reservation,
vehicle stock as in-transit warehouse, valuation left open with unit cost on
batch, bin locations deferred, negative stock forbidden).

Phase 1 implemented:

- New tables: companies, branches, warehouses (Main/Quarantine/Transit),
  stock batches, inventory balances (warehouse + product + batch),
  warehouse product settings (minimum stock per warehouse), unit
  conversions, reservations/allocations and transfers (structure only;
  their logic is Phase 3/4).
- Product gains `TrackBatch`, `TrackExpiry`, `ShelfLifeDays`; movements gain
  warehouse, batch, movement type, reference, original quantity/unit and
  reversal/user placeholders.
- The `WarehouseBatchPhase1` migration seeds the default company/branch and
  the three warehouses, creates a `LEGACY` batch per product with stock or
  history, backfills balances and old movements, and raises an error if the
  sum of balances does not reconcile with the previous inventory totals.
- Existing endpoints keep their behavior; manual movements now write the
  default warehouse and legacy/system batch and keep the legacy inventory
  table in sync during the transition. New read endpoints:
  `GET /api/v1/warehouses`, `GET /api/v1/inventory/balances`.
- Verified against real PostgreSQL with a simulated post-stabilization
  database: migration, backfill and reconciliation preserved data, and the
  earlier functional checks (in/out/insufficient/idempotent/delete 409,
  concurrent outs) still pass.

Remaining: Phase 2 batch-aware receipts and FEFO issue, Phase 3
reservations, Phase 4 transfers/quarantine, Phase 5 alerts/UI. The legacy
`Inventories` table is removed in a later migration after reconciliation is
trusted in production.

## Warehouse / batch model — Phase 2 (batch receipts and FEFO issue)

Phase 2 implemented (no new migration needed; the Phase 1 schema already
carried every field):

- `POST /api/v1/inventory/receipts`: batch-based goods receipt into a chosen
  warehouse with batch code, production/expiry dates, unit cost and supplier
  placeholder. Batch code is required for batch-tracked products and expiry
  date for expiry-tracked products (Persian validation errors). Receiving an
  already-expired batch into the main warehouse is rejected; it may only go
  to quarantine with a stated reason. A second receipt of the same
  product + batch code + expiry reuses the same batch record. Unit
  conversion applies on receipt (e.g. 2 cartons × 12 = 24 pieces) and the
  movement keeps both the original quantity/unit and the base-unit quantity.
  Idempotency keys are honored exactly like manual movements.
- Stock-out (`POST /api/v1/inventory/movements` with `type: "out"`) now
  allocates FEFO across batches in the warehouse: nearest expiry first,
  no-expiry (LEGACY) batches last, expired batches and reserved quantity
  excluded from available stock. A multi-batch issue writes one immutable
  movement line per batch; the response carries all `lines`, and replaying
  the same idempotency key returns the same lines without changing stock.
  A specific `stockBatchId` may be chosen; choosing an expired batch is
  rejected. Manual movements also accept `warehouseId` and `unit`.
- Products expose `trackBatch`, `trackExpiry`, `shelfLifeDays` and
  `unitConversions` on create/update/read, with validation (positive factor,
  no duplicate conversion unit, conversion unit different from base unit).
- `GET /api/v1/inventory/batches?expiringWithinDays=30` lists batches with
  stock that are expired or near expiry. Balances now include production
  date and unit cost; movement history includes warehouse and batch.
- Frontend (Persian RTL): batch receipt form with warehouse selector, unit
  selector from the product's conversions, batch/expiry fields shown when
  the product tracks them; warehouse selector on manual movements; stock
  by batch table with near-expiry/expired indication; batch tracking and
  unit-conversion fields in the product form. Stable idempotency key per
  submission attempt, server errors shown to the user.
- Verified against real PostgreSQL starting from a post-Phase-1 database:
  21/21 checks passed, including 2-carton receipt = 24 pieces, FEFO split
  across batches with LEGACY untouched, expired stock excluded from
  available quantity, expired receipt quarantine rule, idempotent receipt
  and issue replays, and 10 concurrent outs against stock 6 yielding
  exactly 6 successes. Backend and test projects build; `dotnet test`
  execution still cannot complete in the preparation environment
  (testhost connection timeout), so CI remains the place to confirm the
  official test run once the workflow file is applied.

## Phase 3: stock reservations

- `POST /api/v1/inventory/reservations` reserves stock with FEFO allocation
  across batches (nearest expiry first, no-expiry LEGACY last; expired
  batches and already-reserved quantity excluded). Items may span multiple
  products; unit conversion applies. Insufficient available stock rejects
  the whole reservation with the available quantity (no silent partial
  reservation). Only the main warehouse is reservable; quarantine and
  in-transit stock is not sellable. Reference type/id is an order
  placeholder until the sales module exists.
- Reservation lifetime defaults to 48 hours, configurable via
  `Inventory:ReservationLifetimeHours`. Overdue reservations are released
  by a background sweep (`Inventory:ReservationExpirySweepMinutes`, default
  5) and lazily on reads, allocation and manual stock-out, so available
  stock is always correct.
- `POST /api/v1/inventory/reservations/{id}/release` releases fully or
  partially (partial release takes from the latest-expiry lines first,
  keeping the FEFO allocation). `.../consume` converts the reservation to
  `SalesIssue` movements per allocation line, supports partial consumption
  (remainder stays active), and links movements to the allocation and
  reference document. `GET` list/detail with status/product/warehouse
  filters. Statuses: Active, PartiallyConsumed, Consumed, Released,
  Expired.
- Available stock (physical − reserved, non-expired batches) is exposed on
  `GET /api/v1/inventory` and balances; low-stock warnings use available
  quantity. Manual stock-out cannot take reserved stock.
- Idempotency keys are honored on create, consume and release (operation
  keys stored in `ReservationOperations`, added by migration
  `ReservationOperationsPhase3`); concurrency uses the warehouse+product
  advisory lock, locks taken in product-id order for multi-item documents.
- Frontend (Persian RTL): reservation form (warehouse/product/quantity/
  unit/order reference), reservation list with status, expiry countdown and
  allocation lines, consume/release actions with confirmation, and
  physical/reserved/available columns in the inventory table.
- Verified against real PostgreSQL from a post-Phase-2 database: 25/25
  checks passed, including FEFO reservation split (EARLY 24 + LATE 6),
  over-reservation and manual-out rejection with available=9, partial
  consume/release with idempotent replays, expiry freeing stock, and 10
  concurrent reservations against available 6 yielding exactly 6 successes.
  Backend, test project and frontend build; `dotnet test` execution still
  cannot complete in the preparation environment (testhost timeout).

Remaining at that point: Phase 4 transfers/quarantine returns, Phase 5
alerts/UI completion, and removing the legacy `Inventories` table after
reconciliation is trusted.

## Phase 4: inter-warehouse transfers and quarantine

- Two-step transfers through the in-transit warehouse:
  `POST /api/v1/inventory/transfers` creates a draft with FEFO batch
  allocation (or a chosen batch; expired batches may only go to
  quarantine, and a quarantine destination requires a reason). Creating a
  draft does not reserve stock. `.../transfers/{id}/ship` moves stock
  source → in-transit (`TransferOut`/`TransferIn` pair per line, same
  batch and expiry); reserved stock cannot be transferred.
  `.../transfers/{id}/receive` moves in-transit → destination and supports
  partial receipt (status `PartiallyReceived`, remainder stays in
  transit); a per-line shortage quantity with a mandatory reason writes a
  separate `AdjustmentOut` shortage document. `.../transfers/{id}/cancel`
  works only before any receipt and returns in-transit stock to the
  source. Statuses: Draft, InTransit, PartiallyReceived, Received,
  Cancelled. At every moment source + in-transit + destination is
  constant except for documented shortages. `GET` list/detail with
  status/warehouse filters.
- Quarantine: `POST /api/v1/inventory/quarantine/returns` receives
  customer returns/damaged goods into quarantine with a mandatory reason
  and an original-document reference placeholder (`referenceType`/
  `referenceId` until the sales module exists), linked to the original
  batch or a marked return batch (`IsReturnBatch`) with declared expiry.
  `POST /api/v1/inventory/quarantine/release` returns healthy,
  non-expired stock to a main warehouse with the inspection result/reason
  (`ReturnToStock` pair). `POST /api/v1/inventory/write-offs` writes off
  expired (`Expiry`) or damaged (`Damage`) stock from quarantine or a main
  warehouse with a mandatory reason; expiry write-off only takes expired
  batches, reserved stock cannot be written off, and physical stock drops
  through immutable `ExpiryWriteOff`/`DamageWriteOff` movements.
- Quarantine and in-transit stock is never sellable: balances and batch
  alerts report `availableQuantity = 0` for quarantine/transit rows and
  expired batches, reservations stay main-warehouse-only, and manual
  movements are blocked on the in-transit warehouse and for stock-out of
  quarantine (release/write-off documents are the only way out).
- `POST/PUT /api/v1/warehouses` manage main/quarantine warehouses (unique
  code per branch, type immutable, no delete — deactivate instead) so a
  second main warehouse can be a transfer destination; the in-transit
  warehouse stays system-managed.
- Idempotency keys are honored on transfer create/ship/receive/cancel
  (operation keys in `TransferOperations`, migration
  `TransferQuarantinePhase4`, which also adds transfer reason/transit
  warehouse/cancelled-at, line shortage quantity and the return-batch
  flag) and on quarantine return/release/write-off movements. Concurrency
  uses warehouse+product advisory locks taken in fixed
  (warehouse, product) order for multi-warehouse documents.
- Frontend (Persian RTL): warehouse creation form, transfer form
  (product/source/destination/quantity/unit/optional batch/reason, draft
  or create-and-ship), transfer list with status, per-line partial
  receive and shortage inputs with shortage reason, ship/cancel actions
  with confirmation; quarantine return form, quarantine stock table,
  release form with inspection reason, and a damage/expiry write-off form
  with confirmation. Stable idempotency key per attempt, server errors
  shown. Movement history shows Persian document-type labels.
- Verified against real PostgreSQL 16.4 starting from a simulated
  post-stabilization database (migrations applied through Phase 4, legacy
  stock preserved): 52/52 HTTP checks passed, including reserved stock
  blocked from transfer (available=9), ship main 24 / transit 15 /
  destination 0, partial receive 6 then 8 + shortage 1 (destination 14,
  separate shortage document), cancel restoring the source and being
  rejected after partial receipt, quarantine return/release/damage and
  expiry write-offs with available-stock numbers, expired stock excluded
  from available (physical 25, available 18) then written off,
  idempotent replays of ship/receive/cancel/return/release/write-off,
  10 concurrent ships and 10 concurrent write-offs against stock 6
  yielding exactly 6 successes each, ledger-to-balance reconciliation for
  every balance, legacy inventory view in sync, and data surviving an API
  restart. Backend, test project and frontend (`npm ci` + build) build;
  `dotnet test` execution still cannot complete in the preparation
  environment (testhost connection timeout), so CI remains the place to
  confirm the official test run.

Remaining: Phase 5 alerts/UI completion and removing the legacy
`Inventories` table after reconciliation is trusted in production.
Authentication/roles are still not built, so sensitive documents
(write-offs, adjustments) rely on manual management approval until users
exist.
