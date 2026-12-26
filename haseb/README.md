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
  `dotnet-ef migrations add <Name> --project backend/Haseb.Api/Haseb.Api.csproj --startup-project backend/Haseb.Api/Haseb.Api.csproj --output-dir Migrations --namespace Haseb.Api.Migrations`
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

Remaining at that point: Phase 5 alerts/UI completion and removing the
legacy `Inventories` table after reconciliation is trusted in production.
Authentication/roles are still not built, so sensitive documents
(write-offs, adjustments) rely on manual management approval until users
exist.

## Phase 5: inventory alerts and UI completion (final warehouse phase)

All five warehouse phases are now implemented and merged into
`implementation-v0.1`: stabilization (PR #1), design (PR #2), Phase 1
structure/balances/LEGACY (PR #3), Phase 2 batch receipts/FEFO (PR #4),
Phase 3 reservations (PR #5), Phase 4 transfers/quarantine (PR #6) and
Phase 5 alerts/UI (PR #7). No new migration was needed; alerts are
computed read-only from balances, reservations and transfers.

- `GET /api/v1/inventory/alerts` returns `generatedAt`, the thresholds
  used, counts by type and by severity, and alerts sorted by severity
  (critical, warning, info) then nearest due date, with no duplicates per
  entity + type. Persian title/message, severity, entity ids, quantities
  and dates are included. Alert types:
  - `NearExpiry`: batch with stock in a main warehouse expiring within
    the window and not yet expired (≤7 days critical, ≤14 warning, else
    info).
  - `ExpiredPending`: expired batch with stock in a main or quarantine
    warehouse still awaiting an expiry write-off (critical). In-transit
    stock is excluded because write-offs cannot be posted there; it
    surfaces on receipt.
  - `LowAvailableStock`: available stock (physical − reserved over
    non-expired batches of that main warehouse) at or below the
    warehouse minimum, only when the minimum is > 0; physical, reserved,
    available, expired and minimum quantities are reported (available
    ≤ 0 is critical). Overdue reservations are released before computing.
  - `ReservationExpiring`: active/partially-consumed reservation whose
    lifetime ends within the window (≤2h critical, ≤6h warning, else
    info), with remaining quantity and allocation items.
  - `StaleTransfer`: shipped, not fully received transfer older than the
    threshold (≥2× threshold is critical), with remaining quantity,
    route and age.
- Thresholds come from configuration and can be overridden per request
  (`?expiringWithinDays=&reservationExpiringWithinHours=&transferStaleDays=`,
  validated with Persian 400 errors):
  `Inventory:NearExpiryAlertDays` (default 30),
  `Inventory:ReservationExpiringAlertHours` (default 12) and
  `Inventory:StaleTransferAlertDays` (default 3). Invalid configuration
  fails fast at startup.
- `GET /api/v1/inventory/fefo-suggestion?warehouseId=&productId=&quantity=&unit=`
  is a read-only FEFO allocation preview (same order as real allocation:
  nearest expiry first, no-expiry last; expired batches and reserved
  quantity excluded) returning per-batch lines plus available, allocated
  and shortfall quantities. Main warehouses only; unit conversion applies.
- Frontend (Persian RTL): alert panel with severity/type counts, type
  filter, loading/empty/error states and drill-down from each alert to the
  batch inventory, stock status, reservations or transfers view with the
  target row highlighted; batch inventory view completed (batch code,
  production/expiry dates with days remaining, physical/reserved/
  available, separate near-expiry/expired/quarantine/transit badges,
  warehouse filter, near-expiry/expired-only filter, FEFO ordering);
  live FEFO preview in the reservation form and the manual stock-out form
  showing suggested batches, available quantity and shortfall before
  submitting.
- Backend tests added in `Phase5AlertTests.cs` (near-expiry boundary
  10d-in/31d-out with expired as a separate type, low-available with an
  active reservation and after release, zero-minimum and expired
  exclusion, expired pending in main/quarantine, reservation-expiring
  window, stale-transfer threshold with partial/full receipt, FEFO
  suggestion respecting reserved/expired, counts/sort/no-duplicates).
- Verified against real PostgreSQL 16.4 starting from a simulated
  post-stabilization database (migrations through Phase 4, legacy stock
  preserved): 52/52 HTTP checks passed, including a batch expiring in 10
  days in the 30-day alert (31-day batch out, added by a 31-day override),
  low-available alert with an active reservation (physical 39, reserved
  15, available 17, expired 7, minimum 25) disappearing after release,
  expired-pending in main (7) and quarantine (3) clearing after write-off,
  reservation expiring in 6h and a 4-day stale transfer with remaining 8
  → 5 after partial receipt → gone after full receipt, FEFO suggestion
  lines (FAR31:5 + LATE:7 of 12, available 25, shortfall 5 on 30),
  threshold overrides and invalid-threshold 400s, 10 concurrent alert
  reads, regression receipt/FEFO-out/reservation-consume/quarantine
  checks, ledger-to-balance reconciliation, and data surviving an API
  restart. Backend, test project and frontend (`npm ci` + build) build.

Still unverified / remaining, honestly:

- `dotnet test` execution still cannot complete in the preparation
  environment (testhost connection timeout after 90s); the official test
  run must be confirmed in CI/Codespaces. The Phase 5 behavior above was
  proven against real PostgreSQL over HTTP instead.
- The CI workflow file (`.github/workflows/erp-tests.yml`) is still not on
  GitHub because the GitHub App lacks the `workflows` permission, so CI
  does not yet run the backend/frontend builds and tests.
- Docker Compose in the owner's Codespaces has not been verified yet.
- Authentication/roles/audit are still not built; sensitive documents
  (write-offs, adjustments) rely on manual management approval until
  users exist. The legacy `Inventories` table is removed in a later
  migration after reconciliation is trusted in production.
- Next recommended module: customers + orders vertical (customer credit,
  order → reservation → loading/delivery → receipt), reusing the
  reservation reference placeholder built in Phase 3.

## Customer + order cycle — Phase A (customers and price lists, PR #8)

Design: `docs/design/customer-order-cycle-fa.md` (entities for the whole
cycle, order status lifecycle Draft → Confirmed → Reserved/ReadyToLoad →
Loaded → Delivered/PartiallyDelivered → Completed + Cancelled, credit
rule, discount ceiling, configurable tax, reservation integration,
returns to quarantine, invoice/receipt/balance model without double-entry
accounting, and the Phase A/B/C plan with acceptance criteria).
Configurable defaults chosen: default payment terms 30 days
(`Sales:DefaultPaymentTermsDays`, fail-fast when invalid), new-customer
credit limit 0 = cash-only until a manager raises it, discount ceiling
10% (`Sales:MaxDiscountPercent`, Phase B), tax rate 10%
(`Sales:TaxRatePercent`, Phase C), reservation lifetime 48h (existing).

Phase A implemented:

- `Customer`: branch-scoped unique code, name, type
  (Retail/Wholesale/Distributor/Other with Persian labels), contact
  name/phone, city/address, optional tax/economic id, credit limit
  (decimal, 0 = cash-only), payment terms days (0–365), optional price
  list assignment, active flag, UTC created/updated, idempotency key on
  create. Endpoints: `GET/POST /api/v1/customers` (search + active
  filter + pagination), `GET/PUT/DELETE /api/v1/customers/{id}`,
  `POST .../activate|deactivate`. Persian server validation; duplicate
  code is 409; assigning an inactive price list is 400 (keeping an
  existing assignment that later became inactive does not block edits).
  Delete is allowed only without history — the guard lives in
  `CustomerService.DeleteAsync`, where Phase B/C document tables plug
  in; with history the answer is 409 with the Persian deactivate
  message. No order/invoice tables exist yet, so no fake history.
- `PriceList` + `PriceListItem`: unique code, name, description, active,
  at most one active default (filtered unique index; a new default
  replaces the old), items are product + unit price per base unit with
  optional effective-from/to dates; overlapping effective ranges for one
  product in one list are rejected (409). Endpoints:
  `GET/POST /api/v1/price-lists`, `GET/PUT/DELETE /api/v1/price-lists/{id}`,
  `GET/POST /api/v1/price-lists/{id}/items`,
  `PUT/DELETE /api/v1/price-lists/{id}/items/{itemId}`. A price list
  assigned to a customer cannot be deleted (409, deactivate instead);
  its items cascade with it because order prices are snapshotted, and a
  product with price items can no longer be deleted (409).
- Price resolution `GET /api/v1/customers/{id}/prices/{productId}?date=`:
  customer's active list → active default list → product base sale price
  (`Product.Price`, which already existed and stays the fallback; the
  product form already edits it as «قیمت فروش»). The response carries the
  unit price, base price, source and source list for Phase B snapshotting.
- Customer balance `GET /api/v1/customers/{id}/balance`: the Phase C
  structure (open invoices, return credits, payments, receivables,
  balance, available credit = limit − receivables) with real zeros —
  no invoices or payments can exist yet, so nothing is faked. Customer
  list/detail also carry balance and available credit.
- Migration `CustomerOrderPhaseA` is additive only (Customers,
  PriceLists, PriceListItems + indexes/FKs with Restrict except item
  cascade) and safe on the existing database.
- Frontend (Persian RTL): «مشتریان و قیمت‌ها» page with customer
  list/search/active filter, customer form (type, contact, credit
  limit, payment terms, price list, active), balance/available-credit
  columns, activate/deactivate/delete with confirmation, price-list
  management and price-item form/table with effective dates. Stable
  idempotency key per create attempt; server errors are shown.
- Backend tests added in `CustomerOrderPhaseATests.cs` (duplicate code,
  Persian validation, idempotent replay, deactivate/activate/delete,
  zero balance, single active default, assigned-list delete block,
  inactive-assignment rules, overlapping/adjacent effective ranges,
  three-layer price resolution with effective dates and inactive-list
  fallback, product-with-price-item delete conflict).
- Verified against real PostgreSQL 16.4 starting from a simulated
  post-stabilization database (all 5 migrations applied, legacy stock 6
  and base price 150,000 preserved): 53/53 HTTP checks passed, including
  customer create with default terms 30 and credit 5,000,000, duplicate
  code 409, idempotent replays, price 800 from the customer list / 900
  from the default list / 1,000 base price, past/future effective rows
  (700/850) with today falling back to 900, balance 0 with available
  credit equal to the limit, assigned price-list delete 409,
  inactive-list fallback and assignment rejection, exactly one active
  default, deactivate/activate/delete-without-history, product with
  price items delete 409, 10 concurrent same-code creates yielding
  exactly 1 success and 9 conflicts, regression receipt 20 → reservation
  5 (physical 20, reserved 5, available 15) → consume (15/0/15), and
  data surviving an API restart. Backend, test project and frontend
  (`npm ci` + build) build.

Still unverified / remaining, honestly:

- `dotnet test` execution still cannot complete in the preparation
  environment (testhost connection timeout after 90s, tried once for
  this phase); the official test run must be confirmed in
  CI/Codespaces. Phase A behavior above was proven against real
  PostgreSQL over HTTP instead.
- The CI workflow file (`.github/workflows/erp-tests.yml`) is still not
  on GitHub because the GitHub App lacks the `workflows` permission.
- Docker Compose in the owner's Codespaces has not been verified yet.
- Authentication/roles/audit are still not built; manager-approval rules
  in the design (credit exceptions, discount ceiling, inactive customer)
  land with Phase B as approval flags until users exist.
- Next: Phase B (sales order + reservation + credit/discount control),
  then Phase C (delivery, invoice, returns to quarantine, receipts).

## Customer + order cycle — Phase B (sales orders + reservation, PR #9)

Phase B implemented on top of the Phase A design
(`docs/design/customer-order-cycle-fa.md` sections 3–6):

- `SalesOrder`/`SalesOrderLine` (migration `CustomerOrderPhaseB`, additive):
  unique order number (`SO-000001`), customer, source warehouse (main only),
  status Draft/Confirmed/Reserved/Loaded/PartiallyDelivered/Delivered/
  Completed/Cancelled (Loaded+ transitions land in Phase C; the enum and
  allowed-transition rules already exist), line product/quantity/unit with
  conversion to base quantity, unit-price snapshot per base unit from the
  three-layer pricing (customer list → default list → base price; explicit
  manual override recorded as `ManualOverride`), line discount %, order
  discount % or amount, tax-rate snapshot from `Sales:TaxRatePercent`
  (default 10%, fail-fast when invalid), server-computed subtotal / line
  discount / order discount / tax / grand total (half-up rounding at line
  level, order discount allocated proportionally, document total = sum of
  lines), manager-approval flags + reasons + approver for credit/discount
  exceptions, reservation link, needs-re-reservation flag, confirm/cancel
  timestamps and cancel reason, idempotency keys for create/confirm/cancel.
- Endpoints: `POST /api/v1/orders` (draft), `PUT /api/v1/orders/{id}`
  (draft only), `GET /api/v1/orders` (status/customer/warehouse/search/
  needs-re-reservation filters + pagination, carries the configured
  discount ceiling and tax rate), `GET /api/v1/orders/{id}`,
  `POST /api/v1/orders/{id}/confirm|cancel|re-reserve`. Invalid transitions
  are Persian 409 with the current status and allowed transitions; a
  cancelled order can never confirm or load.
- Confirm (one transaction under per-order and per-customer advisory locks,
  so concurrent confirms cannot pass the credit limit together): inactive
  customer is 409; credit check is receivables + confirmed-uninvoiced
  exposure + this total ≤ credit limit (limit 0 = cash-only), otherwise
  409 with `requiresCreditApproval` unless manager approval flag + reason
  are recorded; line/order discount above `Sales:MaxDiscountPercent`
  (default 10%) is 409 with `requiresDiscountApproval` unless approved
  with reason. On success the existing FEFO reservation service creates a
  48h reservation (`ReferenceType=Order`, order id) and the order becomes
  Reserved. Insufficient stock is 409 with per-product shortage details,
  the order stays Confirmed (unreserved, needs-re-reservation) and no
  partial reservation is created.
- Cancel (reason required) releases the reservation immediately.
  Reservation expiry returns a Reserved order to Confirmed with the
  needs-re-reservation flag — lazily on order reads/actions and in the
  background expiry sweep; `re-reserve` creates a fresh reservation when
  stock is available. Double-submit of create/confirm/cancel/re-reserve
  with the same idempotency key replays instead of duplicating.
- Customer delete now returns 409 when the customer has any order;
  customer balance reports `confirmedOrderExposure` and available credit
  is limit − receivables − confirmed-uninvoiced exposure. A product with
  order lines can no longer be deleted.
- Frontend (Persian RTL): «فروش و سفارش‌ها» page with order list/status/
  search/needs-re-reservation filters, order form with line editor
  (customer with credit summary, warehouse, product, quantity/unit with
  conversions, automatic price from the pricing endpoint with source,
  optional manual price, line/order discounts, live totals preview,
  available-stock hint), order detail with lines/totals/approvals/
  reservation state and warnings, and confirm/cancel/re-reserve actions
  with confirmations and manager-approval reason prompts when the server
  requires them.
- Backend tests added in `CustomerOrderPhaseBTests.cs` (totals math with
  discounts+tax, price snapshot surviving a price-list change, FEFO
  reservation + cancel release, inactive customer, credit exceeded →
  approval recorded, zero-limit cash sale, discount ceiling, insufficient
  stock without partial reservation, expiry flag + re-reserve, idempotent
  create/confirm, draft-only editing, cancel reason, customer-with-order
  delete block).
- Verified against real PostgreSQL 16.4 (fresh database, all 6 migrations
  applied): 53/53 HTTP checks passed, including draft totals
  8000 − 800 line discount − 360 order discount + 684 tax = 7524 with the
  800 customer-list snapshot surviving a later price change to 2000,
  confirm creating the FEFO reservation (EARLY batch first) with available
  20 → 10, balance exposure 7524 / available credit 992,476, cancel
  releasing back to 20, cancelled-order confirm 409, inactive customer
  draft/confirm 409, credit 11,000 over a 5,000 limit rejected then
  approved with reason/approver recorded, 15% line discount rejected then
  approved, insufficient stock (need 15, available 10) staying Confirmed
  with zero reservation rows, re-reserve after receipt, reservation expiry
  flagging the order and freeing stock 5 → 20, unit conversion
  (1 carton = 12 base, total 26,400), customer-with-orders delete 409,
  two concurrent confirms competing for stock 30 with orders of 20
  yielding exactly one Reserved and available 10 (never negative), two
  concurrent confirms against a 15,000 credit limit with orders of 11,000
  yielding exactly one success and exposure 11,000, and warehouse/customer
  regression spot-checks (alerts, pricing endpoint, list filters).
  Backend, test project and frontend build.

Still unverified / remaining, honestly:

- `dotnet test` execution still cannot complete in the preparation
  environment (testhost connection timeout after 90s, tried once for this
  phase); Phase B behavior above was proven against real PostgreSQL over
  HTTP instead. The official test run must be confirmed in CI/Codespaces.
- The CI workflow file is still not on GitHub (GitHub App lacks the
  `workflows` permission); Docker Compose in the owner's Codespaces is
  still unverified.
- Authentication/roles/audit are still not built; manager approvals are
  recorded as flag + reason + approver name until users exist.
- Next: Phase C (loading/delivery full+partial, final invoice, returns to
  quarantine with credit after inspection, customer payments with
  multi-invoice allocation, real customer balance).

## Customer + order cycle — Phase C (loading, delivery, invoice, returns, receipt, PR #10)

Phase C completes the order-to-cash cycle on the Phase A/B design
(`docs/design/customer-order-cycle-fa.md` sections 3, 6 and 7):

- Loading (`POST /api/v1/orders/{id}/load`, full or partial per line in base
  units): consumes the order's FEFO reservation per batch, writes
  `SalesIssue` out of the main warehouse and `TransferIn` into the vehicle
  in-transit warehouse, creates a `LOAD-000001` document with batch lines;
  unloaded remainder stays explicit and can load later. Expired batches are
  never loaded (409 + needs-re-reservation; `re-reserve` now also works for
  the unloaded remainder of a Loaded/PartiallyDelivered order). Cancel after
  loading is 409 — the correct path is return/completion.
- Delivery (`POST /api/v1/orders/{id}/deliver`, full or partial): stock
  leaves the in-transit warehouse per loading batch (`DLV-000001`, receiver
  recorded), order becomes PartiallyDelivered/Delivered with delivered and
  remaining quantities per line, and **one final invoice per delivery**
  (`INV-000001`) is issued in the same transaction — invoice lines snapshot
  the order line price/discounts/tax, allocated by cumulative delivered
  share so partial invoices sum exactly to the order total; due date =
  issue date + customer payment terms; payment status
  Unpaid/PartiallyPaid/Paid/Overdue is computed from allocations, never
  stored. Invoices have no delete/edit endpoint.
- Completion (`POST /api/v1/orders/{id}/complete`): from Delivered directly;
  from Loaded/PartiallyDelivered only with a reason for cancelling the
  remainder — the remaining reservation is released and undelivered vehicle
  stock returns to the main warehouse with transfer movements.
- Returns (`POST /api/v1/orders/{id}/returns`, `RET-000001`): only from
  delivered-minus-returned quantity, batch-traced from delivery lines,
  physical receipt always into the quarantine warehouse (not sellable).
  Credit is issued **only after inspection approval**
  (`POST /api/v1/returns/{id}/approve`) and only for the accepted quantity
  as a credit note (`CN-000001`, cumulative share of the order-line total),
  auto-applied to the linked invoice first, then oldest open invoices;
  stock stays in quarantine until the existing release/write-off documents
  decide it. Fully rejected returns issue no credit.
- Payments (`POST /api/v1/payments`, `PAY-000001`): amount/method
  (cash/card/cheque/transfer/other)/date/reference with allocation to one
  or many invoices (allocation above an invoice's remaining balance is
  rejected); the unallocated remainder is customer prepayment/credit and is
  auto-applied to future invoices at issue (manual apply:
  `POST /api/v1/customers/{id}/apply-credit`). A wrong payment is corrected
  with a reversal document (`POST /api/v1/payments/{id}/reverse`, reason
  required), never deleted; reversed payments leave all calculations.
- Customer balance is now real and always computed from documents:
  balance = invoices − approved return credits − payments; credit exposure
  = balance + uninvoiced remainder of confirmed orders, so a delivered
  amount moves from order exposure to invoice receivable without double
  counting. Confirm also requires manager approval when the customer has an
  overdue unpaid invoice. `GET /api/v1/customers/{id}/statement` returns
  balance, available credit, unapplied credit, overdue totals, statement
  entries with running balance, invoices, payments and returns;
  `GET /api/v1/reports/overdue-invoices` lists overdue invoices;
  `GET /api/v1/orders/{id}/documents|timeline` returns the order's
  loadings/deliveries/invoices/returns and its created→confirmed→reserved→
  loaded→delivered→invoiced→returned→paid timeline. Per-product tax-rate
  override (`Product.TaxRatePercent`, 0 = exempt) now snapshots into order
  lines ahead of `Sales:TaxRatePercent`. All Phase C documents are
  idempotent by key and final documents are never deleted.
- Frontend (Persian RTL): order detail gains load/deliver/return/complete
  actions with per-line quantity prompts, loaded/delivered/returned
  quantities, order documents and timeline; new «فاکتورها و وصول» page with
  invoice list (status/search/overdue filters) and detail, payment form
  with multi-invoice allocation and prepayment preview, payments list with
  reversal, returns list with inspection approval, and customer statement
  with balance/available credit/overdue/prepayment and running-balance
  entries. Confirmations, server errors and idempotency keys throughout.
- Backend tests added in `CustomerOrderPhaseCTests.cs` (partial
  load/deliver/invoice/payment/return cycle with exact numbers, overpayment
  credit applied to the next invoice, allocation-over-remaining rejection,
  payment reversal, partial completion returning vehicle stock,
  deliver-before-load and load-cancelled conflicts, overdue blocking new
  credit orders, tax-exempt product, timeline events).
- Verified against real PostgreSQL 16.4 (fresh database, all 7 migrations
  applied; Phase C migration also applied over a Phase B database with an
  existing customer preserved): 66/66 HTTP checks passed, including order
  7,524 (10 × 800 list price, 10% line + 5% order discount, 10% tax),
  partial load 4 from the EARLY batch (main 20/10/10 → 16/6/10 physical/
  reserved/available, transit 4), load double-submit replay, cancel after
  load 409, deliver-before-load 409, first invoice 3,009.6 due +30 days
  with exposure 3,009.6 balance + 4,514.4 uninvoiced = 7,524 (no double
  count), partial payment 1,000 → remaining 2,009.6, second delivery invoice
  4,514.4 (invoices sum to 7,524), return 2 to quarantine with no credit
  before inspection, return excess rejected, inspection accepting 1 of 2 →
  credit note 752.4 applied to invoice 2 (remaining 3,762), multi-invoice
  payment 6,000 settling both invoices with 228.4 overpayment credit
  (balance −228.4, available credit 1,000,228.4) auto-applied to the next
  880 invoice (remaining 651.6), statement running balance reconciling to
  651.6, overdue report + overdue blocking a new credit order until manager
  approval, payment reversal restoring the balance, inactive-customer /
  credit-limit / discount-ceiling regressions, customer-with-invoices
  delete 409, invoice delete 405, and ledger reconciliation (receipts 20,
  sales issues 22 = main + transit, transit-in 11, return-to-quarantine 2,
  physical total 11 = 20 − 11 delivered + 2 returned). Backend, test
  project and frontend build.

Still unverified / remaining, honestly:

- `dotnet test` execution still cannot complete in the preparation
  environment (testhost connection timeout after 90s, tried once for this
  phase); Phase C behavior above was proven against real PostgreSQL over
  HTTP instead. The official test run must be confirmed in CI/Codespaces.
- The CI workflow file is still not on GitHub (GitHub App lacks the
  `workflows` permission); Docker Compose in the owner's Codespaces is
  still unverified.
- Authentication/roles/audit Phases A+B are built (identity core,
  server-side permission enforcement, real approver identity, audit log,
  user/role admin API); the login page and management UI are Phase C, so
  the current frontend cannot call protected endpoints yet.
- The customer + order cycle (Phases A–C) is complete. Next candidates:
  purchasing/suppliers, distribution/fleet, and accounting integration —
  each needs its own design step first.

## Authentication / roles / audit — Phases A+B+C (identity, enforcement, audit, UI)

All three phases are implemented: server-side permission enforcement on
every business endpoint, approvals bound to the real approver identity,
the append-only hash-chained audit log, the user/role administration API,
and (Phase C) the Persian RTL login page, forced password change,
permission-aware menus/actions, and the admin UI for users, roles and the
audit log. The frontend sends the access token on every API call, so the
401s from Phase B are gone.

What exists now:

- Users, seeded system roles (مدیر سیستم، مدیر فروش، کارشناس فروش/ویزیتور،
  مدیر انبار، انباردار، مدیر توزیع، راننده، مدیر مالی، اپراتور؛ مدیر خرید و
  کارشناس خرید در فاز A خرید اضافه شدند و حالا ۱۱ نقش است), an operation-level
  operation-level permission catalog mapped to the existing endpoints, and
  the default role↔permission matrix (seeded by migration `AuthPhaseA`;
  existing business data is untouched).
- `POST /api/v1/auth/login`, `POST /api/v1/auth/refresh`,
  `POST /api/v1/auth/logout`, `POST /api/v1/auth/change-password`,
  `GET /api/v1/auth/me`. Short-lived JWT access token (15 min default,
  claims: user id, username, roles, permissions) + rotating refresh token
  (14 days default) stored only as a SHA-256 hash, with reuse detection that
  revokes the whole token family. Web clients get the refresh token in an
  HttpOnly cookie; mobile clients send `clientType: "mobile"` and receive it
  in the response body.
- Passwords hashed with ASP.NET Core Identity `PasswordHasher` (PBKDF2);
  policy: at least 10 characters with a letter and a digit. Account lockout
  after 5 failed logins for 15 minutes, plus a per-IP login rate limit
  (10/minute). All values are configurable under `Auth:*` (see design doc).
- No default password anywhere. The first admin is created only when no
  users exist and `HASEB_ADMIN_USERNAME` / `HASEB_ADMIN_PASSWORD` are set;
  that admin must change the password on first login. Without those
  variables the API still starts, `/health` stays public, a clear warning is
  logged, and login is impossible until bootstrap.
- JWT signing key from `HASEB_JWT_SIGNING_KEY` (at least 32 characters).
  Outside Development a missing/short key stops startup (fail-fast). In
  Development a temporary per-run key is generated with a logged warning so
  Codespaces keeps working; tokens then die on restart.

### Codespaces / Docker setup for auth

Add these to `haseb/.env` (see `.env.example`; never commit `.env`):

```bash
# generate a signing key:
openssl rand -base64 48
```

```dotenv
HASEB_JWT_SIGNING_KEY=<paste the generated value>
HASEB_ADMIN_USERNAME=admin
HASEB_ADMIN_PASSWORD=<a strong password, at least 10 chars with a letter and a digit>
```

Then `docker compose up -d --build`, log in as the admin, and change the
password when `mustChangePassword` is true. After the first admin exists the
`HASEB_ADMIN_*` variables have no effect and can be removed; keep
`HASEB_JWT_SIGNING_KEY` stable, because changing it invalidates access
tokens (refresh tokens keep working).

Security notes: keep `.env` out of Git, use HTTPS in production (the refresh
cookie becomes `Secure` automatically on HTTPS), set
`ASPNETCORE_ENVIRONMENT=Production` when deploying so Swagger stays off and
the signing key is mandatory.

### Phase B: authorization enforcement, approvals and audit

- Every business endpoint requires an authenticated user (fallback policy)
  plus its operation-level permission from the catalog (66 items since
  purchasing Phase A; design doc
  section 7), checked server-side from the token's `perm` claims. Only
  `/health`, `/api/v1`, login, refresh and logout are public; `me` and
  change-password need any authenticated user. Swagger stays
  Development-only and now also requires an authenticated user. Role
  changes take effect at the next token refresh (at most 15 minutes).
- A user who must change a temporary password can only call `me`,
  change-password and logout; everything else returns 403
  `password_change_required` (Persian message) until the password changes.
- Credit-limit and discount-ceiling overrides on order confirm now require
  `orders.credit.approve` / `orders.discount.approve`, a mandatory reason,
  and segregation of duties: the order creator cannot approve their own
  override (system-admin is the only exception, flagged in the audit log).
  The approver id, display name and time are recorded from the token; a
  free-text `approvedBy`/`inspectedBy` in the request body is accepted for
  compatibility but ignored. Return inspection works the same way: the
  return creator cannot inspect their own return.
- Audit log (`AuditLogs`, migration `AuthPhaseB`): append-only with a
  SHA-256 hash chain (each row carries the previous row's hash) and a
  database trigger that rejects UPDATE/DELETE. Login success/failure/
  lockout, password change/reset, credit/discount approvals, order
  confirm/cancel, return approval, quarantine release, stock write-off,
  payment reversal, credit application, price and credit-limit changes,
  deletions, and user/role changes are recorded with actor, action,
  entity, before/after JSON summary, reason, IP and UTC timestamp.
  Read it with `GET /api/v1/audit-logs` (filters: `actorUserId`, `action`,
  `entityType`, `entityId`, `fromUtc`, `toUtc`, paging) and check the
  chain with `GET /api/v1/audit-logs/verify`; both need `audit.view`.
  There is no update/delete API for audit rows.
- User/role administration API (admin UI since Phase C): `GET/POST /api/v1/users`,
  `PUT /api/v1/users/{id}`, `POST /api/v1/users/{id}/reset-password`
  (`users.manage`); `GET/POST /api/v1/roles`,
  `PUT /api/v1/roles/{code}/permissions`, `GET /api/v1/permissions`
  (`roles.manage`). New/reset passwords are temporary and must be changed
  at first login; deactivating a user revokes all their refresh tokens.
  The system-admin role always has every permission and its matrix cannot
  be edited, and the last active system admin cannot be deactivated or
  demoted.

### Phase C: login UI, token handling and admin screens

- Login screen (Persian RTL) with distinct Persian messages for wrong
  credentials / inactive account (401), account lockout (423) and login
  rate limiting (429). A user with a temporary password lands on the
  forced change-password screen and cannot use the app until it changes
  (server gate: 403 `password_change_required`).
- Token storage strategy: the 15-minute JWT access token lives only in
  page memory (`frontend/src/api.ts`) — never in `localStorage` or
  `sessionStorage`. The refresh token never reaches JavaScript on the
  web: it is an HttpOnly `SameSite=Lax` cookie scoped to `/api/v1/auth`.
  On page load the session is restored through that cookie; on a 401 the
  client refreshes once (concurrent refreshes are de-duplicated so token
  rotation cannot trip reuse detection) and retries the request; a second
  401 returns to the login screen. Logout revokes the refresh token
  server-side and clears the cookie.
- Menus and action buttons follow the permissions in the `me` response
  (for example a driver only sees orders/customers, sales cannot see
  write-off, quarantine-release or approval actions, finance screens are
  hidden from non-finance roles). This is UX only: the server remains the
  authority and answers 403 with a Persian message, which the UI shows as
  a toast. The sidebar shows the signed-in user's name and roles.
- Admin screens (visible with `users.manage` / `roles.manage` /
  `audit.view`): users list, create/edit/deactivate, password reset and
  role assignment; roles list, new role, and the role↔permission matrix
  editor (the system-admin matrix is locked, as on the server); audit log
  viewer with actor/action/entity/date filters and a chain-verify button
  that reports the verified record count or the broken record id.

### First login in Codespaces (exact steps)

```bash
cd haseb
cp .env.example .env   # skip if .env already exists
openssl rand -base64 48   # copy the output as HASEB_JWT_SIGNING_KEY
```

Edit `haseb/.env` and set all four values (never commit `.env`):

```dotenv
POSTGRES_PASSWORD=<the existing database password, or a new strong one for a fresh volume>
HASEB_JWT_SIGNING_KEY=<paste the openssl output>
HASEB_ADMIN_USERNAME=admin
HASEB_ADMIN_PASSWORD=<a strong temporary password, at least 10 chars with a letter and a digit>
```

```bash
docker compose up -d --build
```

Open the forwarded port 5173, log in as `admin` with the temporary
password, and set a new password on the forced change screen. Then create
the real staff users from «کاربران و ممیزی» with temporary passwords and
roles; each of them changes their password at first login. After the
first admin exists, `HASEB_ADMIN_*` have no effect and can be removed
from `.env`; keep `HASEB_JWT_SIGNING_KEY` unchanged (rotating it only
invalidates access tokens, refresh sessions keep working).

Remaining limitations: MFA/SSO is deferred by design; role or permission
changes take effect in already-open sessions within the access-token
lifetime (at most 15 minutes, or at next refresh) while deactivation
revokes sessions immediately; the CI workflow file
(`.github/workflows/erp-tests.yml`) is still not on GitHub because the
GitHub App lacks the workflows permission, so backend/frontend builds are
verified manually, not by CI; use HTTPS in production so the refresh
cookie is `Secure`, and set `ASPNETCORE_ENVIRONMENT=Production` outside
Codespaces.

## Purchasing + suppliers — Phase A (suppliers and purchase orders)

Design: `docs/design/purchasing-suppliers-fa.md` (Persian; entities, purchase
order lifecycle, three-way matching, supplier balance, returns to supplier,
permissions/audit, and the A/B/C phase plan). Phases A and B are implemented;
returns to supplier and supplier payments (Phase C) are designed but
**not built yet**.

What exists now:

- Suppliers (`/api/v1/suppliers`): unique code per branch, contact, city and
  address, optional tax id and economic code, default payment terms in days,
  active flag, Persian validation, idempotent create, activate/deactivate,
  and physical delete only when the supplier has no purchase history
  (purchase orders or stock batches); otherwise 409 in Persian and the
  supplier must be deactivated. `StockBatches.SupplierId` is now a real
  foreign key (legacy free-form values without a supplier row are cleared by
  the migration, since no supplier table existed before), and a manual
  inventory receipt that names a supplier must name an existing active one.
- Purchase orders (`/api/v1/purchase-orders`): unique number (`PO-000001`),
  supplier, destination main warehouse, expected delivery date, lines with
  quantity + unit conversion to base unit, unit cost per entered unit (base
  unit cost derived and snapshotted), line discount, order discount
  (percent or amount, amount wins), tax rate snapshotted per order from
  `Purchasing:TaxRatePercent` (default 10; a product-specific rate, with 0
  for exempt, wins), payment terms snapshotted from the supplier, and all
  totals computed server-side with the same rounding rule as sales orders.
  Lifecycle: `Draft → Confirmed → PartiallyReceived → Received → Completed`
  plus `Cancelled`; only drafts are editable, cancel is allowed only before
  any receipt (cancelling a confirmed order needs a reason), closing the
  remainder of a partially received order is explicit, needs a reason, and
  records the cancelled remainder per line. Create/confirm/cancel/complete
  are idempotent, transitions run under a per-order advisory lock, and
  **confirming a purchase order never changes stock** — only a valid
  purchase receipt (Phase B) increases inventory. Inactive supplier,
  warehouse or product blocks create and confirm.
- Permissions: 11 new codes (`suppliers.view/create/update/activate/delete`,
  `purchase-orders.view/create/update/confirm/cancel/complete`) appended to
  the catalog (now 66) and two new system roles, مدیر خرید
  (`purchasing-manager`, all purchasing operations) and کارشناس خرید
  (`purchasing-specialist`, suppliers + draft purchase orders, no
  confirm/cancel/delete), now 11 roles. Warehouse manager, storekeeper and
  finance manager get read-only purchasing visibility. Every endpoint is
  permission-protected server-side; confirm, cancel, complete, draft price
  changes, supplier payment-terms changes, activate/deactivate and delete
  are written to the hash-chained audit log with the authenticated actor.
- Frontend: Persian RTL «خرید و تأمین‌کنندگان» page
  (`frontend/src/PurchasingPage.tsx`) with supplier list/form and purchase
  order list/form/detail, line editor with unit conversion, live totals
  preview (server stays authoritative), status actions with confirmation
  (and a reason prompt where required), permission-based visibility, server
  error messages, and a stable idempotency key per submission attempt.
- Configuration: `Purchasing:TaxRatePercent` (default 10) and
  `Purchasing:DefaultPaymentTermsDays` (default 30), validated at startup.
  In Docker Compose set them as `Purchasing__TaxRatePercent` /
  `Purchasing__DefaultPaymentTermsDays` environment variables if the
  defaults do not fit; no `.env` change is required for the defaults.
- Migration `PurchasingPhaseA` creates `Suppliers`, `PurchaseOrders` and
  `PurchaseOrderLines`, adds the batch→supplier foreign key, and seeds the
  new permissions, roles and matrix rows; existing business data is
  untouched. Deleting a product that has purchase order lines now also
  returns 409.

## Purchasing + suppliers — Phase B (goods receipt and supplier invoice)

- Goods receipts (`/api/v1/purchase-receipts`, number `GR-000001`): the only
  way purchasing stock enters inventory. A receipt is finalized on create
  (no draft, never deleted) against a confirmed purchase order, supports
  partial receipts, and recomputes the order status
  (`Confirmed → PartiallyReceived → Received`) from received quantities.
  Each line carries accepted quantity with unit conversion (the order line's
  snapshotted factor for its own unit), batch code and production/expiry
  dates under the same batch/expiry rules as manual inventory receipts,
  destination warehouse (the order warehouse by default), actual unit cost
  (defaulting to the order cost; edits record the line cost variance), and
  an explicit accepted/rejected split: rejected quantity is either not
  received or goes to quarantine with a reason, never silently into main
  stock, and never fills the order's received quantity. Expired goods are
  rejected into main stock and only enter quarantine with a reason. Stock
  is created through the existing warehouse+product advisory locks, batch,
  balance and immutable movement ledger; movements reference the receipt
  document and the batch supplier comes from the order. Over-receipt needs
  the `purchase-orders.over-receive` permission plus a reason, receipt
  without an order needs `purchase-receipts.without-order` plus a reason
  (otherwise explicitly rejected with 403), creation is idempotent, and
  concurrent receipts against one order are serialized by the per-order
  advisory lock so they cannot over-receive.
- Supplier invoices (`/api/v1/purchase-invoices`, internal number
  `PI-000001`): finalized on create against receipt lines of one purchase
  order (receipts without an order can also be invoiced), with the
  supplier's own invoice number unique per supplier (duplicates get a
  Persian 409, including numbers consumed by reversed invoices), issue
  date, due date from the order's snapshotted payment terms, server-side
  totals with the same rounding rule as purchase orders, and a three-way
  match snapshot per line (ordered vs received vs invoiced quantities,
  quantity variance, unit-cost variance percent). Price variance beyond
  `Purchasing:InvoicePriceTolerancePercent` (default 2%, snapshotted on
  the invoice) or invoiced quantity beyond received quantity flags the
  invoice `Variance`; quantity beyond received additionally needs the
  `purchase-invoices.match.approve` permission and a reason. Match status
  is `Matched` / `Partial` / `Variance`, and
  `GET /api/v1/purchase-orders/{id}/three-way-match` recomputes the live
  match per order. Correction is only by a full reversal credit-note
  document with a reason (`POST /api/v1/purchase-invoices/{id}/reverse`,
  idempotent); finalized invoices are never edited or deleted, and the
  receipt can be re-invoiced under a new supplier number afterwards.
- Supplier payable (`GET /api/v1/suppliers/{id}/payable`,
  `suppliers.balance.view`): always computed, never a stored column —
  total invoiced minus credit notes, with open and overdue invoice counts
  and amounts. Supplier payments (Phase C) will subtract from this balance.
- Permissions: 9 new codes (`purchase-receipts.view/create`,
  `purchase-orders.over-receive`, `purchase-receipts.without-order`,
  `purchase-invoices.view/create/reverse`,
  `purchase-invoices.match.approve`, `suppliers.balance.view`) appended to
  the catalog (now 75). Storekeeper and warehouse manager record receipts;
  over-receipt and without-order receipts stay with the purchasing manager;
  the purchasing specialist enters invoices but reversal and match
  exceptions stay with purchasing/finance managers. Receipt creation,
  over-receipt approval, without-order receipt, invoice finalization,
  match exception and invoice reversal are written to the hash-chained
  audit log with the authenticated actor.
- Frontend: receipt form launched from the purchase order detail (remaining
  quantities, batch/expiry fields conditional on the product, rejected
  split, over-receipt reason), receipt list/detail, supplier invoice
  entry/list/detail with variance highlighting, three-way match view from
  the order detail and the invoices tab, and supplier payable from the
  supplier list and invoice detail (`frontend/src/PurchasingDocuments.tsx`),
  all Persian RTL with permission visibility, server error messages and
  stable idempotency keys.
- Configuration: `Purchasing:InvoicePriceTolerancePercent` (default 2)
  joins the Phase A purchasing settings, validated at startup; in Docker
  Compose set `Purchasing__InvoicePriceTolerancePercent` if the default
  does not fit.
- Migration `PurchasingPhaseB` creates `PurchaseReceipts`,
  `PurchaseReceiptLines`, `PurchaseInvoices` and `PurchaseInvoiceLines`
  and seeds the new permissions and matrix rows; existing business data is
  untouched. Deleting a supplier or product with receipt/invoice history
  now also returns 409.

## Purchasing + suppliers — Phase C (payments, returns, statement, reorder)

- Supplier payments (`/api/v1/supplier-payments`, number `SPAY-000001`):
  amount, method (cash/card/cheque/transfer/other), date and reference,
  allocated to one or many finalized supplier invoices of the same supplier;
  partial payments are supported and the unallocated remainder is a
  prepayment balance. Allocation never exceeds an invoice's remaining
  amount (allocations + applied credit), reversed/credit-note invoices
  cannot be paid (409), and paying a `Variance` invoice additionally needs
  the `purchase-invoices.match.approve` permission (purchasing/finance
  manager) plus a reason, audited as `supplier-payments.variance.approve`.
  Invoice payment status (`Unpaid` / `PartiallyPaid` / `Paid`, plus overdue
  flag and remaining amount) is computed and returned on invoice reads.
  Prepayment and approved return credit are applied automatically to new
  invoices and, on return approval, to open invoices (oldest due date
  first) — except `Variance` invoices, which only take credit through the
  manual `POST /api/v1/suppliers/{id}/apply-credit` with the same approval
  and reason. Payment correction is only by reversal with a reason
  (`POST /api/v1/supplier-payments/{id}/reverse`, idempotent); a reversed
  payment and credit applied from it drop out of every balance and invoice
  status. An invoice with payments/credit applied can no longer be
  reversed (409) until the payment is reversed. Paying an existing debt of
  a deactivated supplier stays allowed; deactivation only blocks new
  purchase commitments. Create/reverse are idempotent and serialized per
  supplier by an advisory lock, so parallel payments cannot over-allocate.
- Returns to supplier (`/api/v1/purchase-returns`, number `PRT-000001`):
  linked to receipt lines and the original batch (order/invoice line kept
  when known), mandatory reason, stock out from main or quarantine through
  the immutable movement ledger (`PurchaseReturn` movements referencing the
  return document). Both the accepted quantity and the rejected-quarantine
  quantity of a receipt line are returnable; the returned total per receipt
  line and source never exceeds what was received there, and never exceeds
  the batch's available (physical − reserved) quantity in the source
  warehouse, so stock never goes negative. Line credit is snapshotted from
  the receipt base unit cost plus the invoice/order/product tax rate. The
  financial effect lands only on approval
  (`POST /api/v1/purchase-returns/{id}/approve`): before that the balance
  is unchanged, and a rejected credit
  (`POST /api/v1/purchase-returns/{id}/reject`, reason required) never
  touches the balance while the stock-out stands. Create/decide are
  idempotent; parallel returns cannot over-return.
- Supplier payable and statement (`GET /api/v1/suppliers/{id}/payable`,
  `GET /api/v1/suppliers/{id}/statement`, `suppliers.balance.view`): the
  balance is always computed — finalized invoices − invoice credit notes −
  approved return credits − non-reversed payments — with total payments,
  total return credits, unapplied prepayment/credit, and open/overdue
  remaining amounts. The statement lists invoices, credit notes, payments,
  payment reversals and returns (pending/rejected shown with zero financial
  effect) with a running balance that reconciles exactly:
  balance = open-invoice remaining − unapplied credit.
- Reorder suggestions (`GET /api/v1/purchase-orders/reorder-suggestions`,
  `purchase-orders.view`, read-only): products whose available stock
  (physical − reserved, non-expired batches, main warehouses) is at or
  below the configured minimum, with shortage, a suggested quantity up to
  `coverFactor` × minimum (query parameter, default 2, range 1–10), and
  the last supplier and base unit cost from the latest receipt (falling
  back to the latest purchase order). No purchase order is created
  automatically.
- Permissions: 6 new codes (`purchase-returns.view/create/approve`,
  `supplier-payments.view/create/reverse`) appended to the catalog
  (now 81). Finance creates/reverses payments and approves return credit
  with the purchasing manager; warehouse and the purchasing specialist
  record returns but cannot approve credit or pay. Payment create/reverse,
  variance payment approval, credit application and return
  create/approve/reject are written to the hash-chained audit log.
- Frontend: payments tab with multi-invoice allocation form (prepayment
  remainder and variance-approval reason shown live), returns tab with
  per-receipt-line returnable quantities and approve/reject actions,
  supplier statement tab with summary, running balance and manual credit
  application, and a reorder-suggestions tab
  (`frontend/src/PurchasingPhaseC.tsx`), all Persian RTL with permission
  visibility, server error messages, confirmations and stable idempotency
  keys. Invoice lists/details show payment status and remaining amount.
- Migration `PurchasingPhaseC` creates `SupplierPayments`,
  `SupplierPaymentAllocations`, `SupplierCreditApplications`,
  `PurchaseReturns` and `PurchaseReturnLines` and seeds the new
  permissions and matrix rows; existing business data is untouched.
  Deleting a supplier or product with payment/return history also returns
  409.

Purchasing Phases A–C are complete. Not yet built (do not treat as done):
unreceived/late-delivery order alerts and a supplier price list; see the
open decisions in the design doc.

## Finance + reports — Phase A (treasury and financial entries)

Design: `docs/design/finance-reports-fa.md` (all three phases: treasury,
reports/aging/cheques, dashboard). Full double-entry accounting is
explicitly deferred; this phase is treasury plus an immutable financial
entry ledger designed so a future journal can be layered on the same
documents. No tax filing is built or implied.

- Treasury accounts (cash/bank): unique code, optional bank/account/IBAN/
  card identifiers (always masked in API responses and UI, never written
  to the audit log), active flag, exactly one active default account, and
  a per-account allow-negative-balance flag (default off). Accounts are
  never deleted; unused ones are deactivated, and the default account
  cannot be deactivated before another account becomes default.
- The migration seeds a default cash account `CASH-MAIN` (صندوق اصلی)
  with allow-negative on, so existing receipt/payment flows keep working
  before the real opening balance is recorded; turn it off after entering
  the opening document. Receipts/payments from before this phase have no
  treasury account and no ledger entry — the opening document must show
  the actual money on that day, not the historical receipt/payment sums.
- Financial documents: opening balance (one finalized per account, may be
  negative only on allow-negative accounts), expense and other income
  with a required category (seeded categories, manageable by the finance
  manager), and account-to-account transfer (two equal entries, atomic).
  Finalized documents are never edited or deleted; correction is a
  reversal document with a required reason that posts opposite entries.
- Immutable ledger (`FinancialEntries`): every money movement posts a
  signed entry with running `BalanceAfter` computed under a per-account
  PostgreSQL advisory lock. Account balance is always the sum of its
  entries and reconciles with the last entry's `BalanceAfter`; a unique
  index on (source type, source id, entry type, account) blocks double
  posting at the database level.
- Customer receipts and supplier payments now select a treasury account
  (explicit choice or the active default) and post their ledger entry in
  the same transaction; reversing them posts the opposite entry on the
  same account, even if it was deactivated since. A supplier payment that
  would drive a no-negative account below zero is rejected with 409 and
  leaves no payment or entry. Cheque method still posts immediately in
  this phase; the cheque lifecycle (received → deposited → cleared/
  bounced, issued cheques) is Phase B in the design doc.
- Permissions: 6 new codes (`finance.accounts.view/manage`,
  `finance.entries.view`, `finance.documents.view/create/reverse`)
  appended to the catalog (now 87). Finance manager has all of them; new
  roles `finance-operator` (view + create documents, no account
  management, no reversal) and `finance-viewer` (view only). Account and
  category changes, document create/reverse and receipt/payment create are
  written to the hash-chained audit log.
- Frontend: Persian treasury page (`frontend/src/FinancePage.tsx`) with
  account balances, account/category management, expense/income/transfer/
  opening forms, document list with reversal, and the entry ledger with
  running balances; treasury account selectors in the customer receipt
  form and the supplier payment form.
- Migration `FinancePhaseA` creates `TreasuryAccounts`,
  `FinanceCategories`, `FinancialDocuments` and `FinancialEntries`, adds
  nullable `TreasuryAccountId` to `CustomerPayments`/`SupplierPayments`,
  and seeds the default account, categories, permissions, roles and
  matrix rows; existing business data is untouched.

## Finance + reports — Phase B (cheques, receivables/payables, reports)

Design: `docs/design/finance-reports-fa.md` sections 4–5. Double-entry
accounting and tax filing remain deferred; the tax summary is
informational only.

- Cheques (`Cheques`): a receipt/payment with method `Cheque` now
  requires cheque number, bank and due date and creates a cheque
  document linked to that receipt/payment. The allocation effect is
  immediate (receivable/payable drops) but **no ledger entry is posted
  until the cheque clears**: received → deposited → cleared (positive
  entry on the bank account) or bounced (no entry; the linked receipt
  is reversed with the bounce reason, so allocations and the receivable
  come back). Issued cheques clear with a negative entry under the
  account's negative-balance rule, or bounce and restore the payable.
  Directly reversing an uncleared cheque receipt/payment is rejected —
  bounce the cheque instead; reversing a cleared cheque's document
  posts the opposite entry and marks the cheque reversed. Duplicate
  active cheque numbers (same customer+bank for received, same bank for
  issued) are rejected. Endorsing a received cheque to a supplier is
  not built. Pre-Phase-B cheque receipts/payments keep their Phase A
  behaviour (immediate entry, no cheque document).
- Reports (server-computed totals, Gregorian API dates, Jalali UI
  filters, Persian CSV export and print view): AR/AP aging buckets
  (current, 1–30, 31–60, 61–90, 90+ by due date) with unapplied
  prepayments shown separately and party balances; overdue/due-soon
  invoice lists; sales report (day/product/customer: gross, discount,
  tax, returns, net) with gross-margin estimate from delivered batch
  unit cost, labelled incomplete when a batch has no cost; purchase
  report (supplier/product/day) plus expense/other-income by category;
  cash flow (inflow/outflow excluding transfers and openings, opening
  and closing balance); inventory valuation at batch unit cost,
  labelled as such while the valuation method (FIFO vs weighted
  average) is still open, with unknown-cost quantity separate; stock
  movement summary; informational tax summary (collected/paid/net).
- Permissions: 3 new codes (`finance.cheques.view/manage`,
  `finance.reports.view`) appended to the catalog (now 90). Finance
  manager has all; finance operator runs the cheque lifecycle but does
  not see Phase B reports (cash flow stays visible via the entry
  ledger); finance viewer sees cheques and reports read-only. Cheque
  create/deposit/clear/bounce are hash-chain audited.
- Frontend: cheque list and actions inside the treasury page, cheque
  fields (Jalali due date) in the customer receipt and supplier payment
  forms, and a Persian reports page (`frontend/src/ReportsPage.tsx`)
  with Jalali date filters, tables, totals, CSV download and print.
- Migration `FinancePhaseB` creates `Cheques` and seeds the new
  permissions and role-matrix rows; existing business data is
  untouched.

Finance Phase B is complete.

## Finance + reports — Phase C (management dashboard, finance alerts)

Design: `docs/design/finance-reports-fa.md` section 6. The dashboard is
read-only and every KPI reuses the Phase B report definitions, so the
dashboard and the reports cannot drift apart.

- `GET /api/v1/finance/dashboard?period=today|week|month|custom&from&to`
  (month = current Jalali month): cash/bank/total treasury balances per
  account, receivables/payables totals with overdue amounts and open
  invoice counts, inventory value (unknown-cost rows separate), period
  net sales, gross profit and margin (labelled incomplete when a batch
  has no cost), purchases, customer receipts, supplier payments,
  expenses, other income and net cash flow from the entry ledger
  (reversals net out), today/Jalali-month sales, gross profit, expenses
  and net cash flow, pending sales/purchase orders, low-stock and
  near-expiry alert counts, finance alert counts, and a daily
  sales/receipts/payments/expenses series for the chart.
- `GET /api/v1/finance/alerts?chequeDueSoonDays&lowBalanceThreshold`:
  overdue customer/supplier invoices (same remaining-amount definition
  as the due reports), open cheques due soon or past due, and
  low/negative active treasury balances. Severity, Persian messages and
  one alert per entity and type (dedupe). Defaults come from
  `Finance:ChequeDueSoonDays` (7) and
  `Finance:LowTreasuryBalanceThreshold` (0) and can be overridden per
  request.
- `GET /api/v1/finance/reconciliation`: final reconciliation checks —
  each treasury account's entry sum vs its last balance-after, cash-flow
  closing vs total balances, receivables/payables vs customer/supplier
  balances, and dashboard totals vs the Phase B reports and the daily
  series. A non-zero difference is a bug, not editable data.
- Permissions: 2 new codes (`finance.dashboard.view`,
  `finance.alerts.view`) appended to the catalog (now 92). Finance
  manager and finance viewer see the dashboard and alerts; finance
  operator sees finance alerts (to chase due dates) but not the
  management dashboard. Migration `FinancePhaseC` only seeds the new
  permissions and role-matrix rows.
- Frontend: Persian RTL dashboard page
  (`frontend/src/DashboardPage.tsx`) with period selection (Jalali
  custom range), KPI cards with drill-down links to reports, treasury,
  orders, purchasing and inventory, a dependency-free SVG daily
  sales/receipts chart, the finance alerts panel (also shown next to
  the inventory alerts panel), and the reconciliation panel with
  loading/empty/error states.

All three finance phases (treasury, cheques + reports, dashboard +
alerts) are complete. Not yet built (do not treat as done): bank
statement matching (reconciled flag on ledger entries), cheque
endorsement, double-entry journal and any tax filing; see the design
doc for exact formulas.

## Distribution + fleet — Phase A (fleet master data)

Design: `docs/design/distribution-fleet-fa.md`. Trips, stop delivery
and driver collection are built in Phase B and treasury handover, trip
closing and vehicle-stock reconciliation in Phase C (next sections);
route optimization and live GPS remain deferred — only coordinate
fields are stored, with no external map dependency.

- Vehicles (`Vehicles`): unique normalized plate (Persian/Arabic digits
  and separators normalized, display plate kept as entered), type
  (Truck/Pickup/Van/Motorcycle/Other), optional weight/volume capacity,
  refrigerated flag and status (Active/Maintenance/Inactive). Creating
  a vehicle auto-creates its own in-transit warehouse (`VEH-{id}`,
  "خودرو {plate}", type `Transit`, not sellable) in the same
  transaction, or maps an existing unassigned transit warehouse.
  Maintenance/inactive is rejected with 409 while the vehicle warehouse
  still holds loaded stock; deactivation also deactivates the vehicle
  warehouse. Delete only without stock/loading history, otherwise 409
  Persian + deactivate; deleting a history-free vehicle also removes
  its auto-created warehouse (a mapped warehouse is kept).
- Drivers (`Drivers`): name and phone required, optional license
  number/type/expiry (expired license is flagged, not blocking),
  active flag and an optional unique link to a user account (inactive
  users cannot be linked). Phase B "my trips" reads this link.
- Routes (`DistributionRoutes`): branch-unique code, name, city/area,
  active flag and optional center coordinates. Customers get one
  primary route via `Customer.RouteId` + `RouteSequence` (visit order)
  and optional `Latitude`/`Longitude`; assignment is a replace-set
  `PUT /api/v1/fleet/routes/{id}/customers` that moves customers from
  other routes and unassigns removed ones. Deleting a route with
  assigned customers is 409.
- API under `/api/v1/fleet` (vehicles, drivers, routes, driver
  user-options for the link picker), idempotency keys on creates,
  Persian errors, hash-chain audit on create/update/status/deactivate/
  delete/assign.
- Permissions: 10 new codes (`fleet.vehicles.view/manage/delete`,
  `fleet.drivers.view/manage/delete`, `fleet.routes.view/manage/
  delete`, `fleet.routes.assign`) appended to the catalog (now 102).
  Distribution manager has all ten; warehouse manager views fleet and
  routes; sales manager views routes/vehicles and assigns customers;
  sales rep views routes; storekeeper views vehicles; the driver role
  has no fleet-admin permission (own-trip access comes in Phase B).
- Frontend: Persian RTL fleet page (`frontend/src/FleetPage.tsx`) with
  vehicle/driver/route tabs, permission-gated menu and actions,
  Jalali license-expiry input/display and customer-route assignment.
- Migration `DistributionPhaseA` creates the three tables, adds the
  customer route/coordinate columns and seeds the new permissions and
  role-matrix rows; existing business data is untouched. The generic
  `TRANSIT` warehouse stays for loadings without a trip.

## Distribution trips + driver collection — Phase B

Design: `docs/design/distribution-fleet-fa.md` sections 4–7. A trip is
operational grouping/ownership over the existing documents — loading,
delivery/invoice, returns and customer receipts are the same
`FulfillmentService` documents, now linked to trip/stop; nothing is
reimplemented in parallel.

- Trips (`DistributionTrips`, number `TRIP-000001`): date, vehicle,
  driver, optional route, status
  `Planned → Loading → Loaded → Departed → InProgress → Completed`
  (plus `Cancelled` from Planned/Loading only when nothing was loaded
  or collected, with a mandatory reason). Invalid transitions are 409
  Persian with the allowed transitions listed. Stops (`TripStops`)
  hold one confirmed/reserved order each with a manual sequence
  (default from `Customer.RouteSequence`); cancelled orders cannot be
  assigned or loaded, unreserved orders cannot load, and an order can
  be on only one active trip (service check + filtered unique index
  on active stops).
- Loading a stop reuses the reservation-consuming loading flow with
  the trip vehicle's own in-transit warehouse (`VEH-{id}`) as the
  destination instead of the generic `TRANSIT`; partial loading per
  line is explicit. Products gained optional `WeightKgPerUnit`,
  `VolumeM3PerUnit` and `RequiresRefrigeration`; capacity and
  cold-chain checks only apply where data is known and are governed
  by `Distribution:CapacityEnforcement` = `Warn` (default, warnings
  returned) or `Block` (rejected unless `allowOverCapacity` is sent
  by a holder of `distribution.trips.override-capacity`, recorded on
  the trip and in audit).
- Stop delivery (full/partial, receiver name required) issues the
  existing per-delivery invoice; the remainder stays on the vehicle.
  A failed stop needs a reason and keeps its goods on the vehicle.
  Customer returns at a stop land on the vehicle warehouse first
  (return status `OnVehicle`); warehouse receipt
  (`POST /api/v1/distribution/vehicle-returns/{id}/receive`,
  `quarantine.return`) moves them into quarantine with stock
  documents, after which the existing inspection/credit flow applies.
- Driver collection (`DriverCollections`, number `COL-000001`) wraps
  the existing customer receipt: the customer balance drops
  immediately, allocations default to the stop order's unpaid
  invoices, but cash/card/cheque stays with the driver as
  `PendingHandover` — the payment has
  `IsPendingTreasuryHandover = true`, no treasury account and no
  treasury ledger entry until the Phase C handover. Driver balance =
  pending collections whose payment was not reversed, split by
  cash/card/cheque (`GET /api/v1/distribution/driver-balances`,
  `/drivers/{id}/balance`, driver-only `/my-balance`).
- Ownership: the driver role now has only
  `distribution.my-trips.view/deliver/collect` (generic order access
  was removed so a driver cannot deliver other orders); "my trips"
  resolves the driver from `Driver.UserId` server-side and another
  driver's trip is 404 for view/deliver/fail/return/collect/
  transition. 8 new permissions appended (catalog now 110):
  `distribution.trips.view/manage/load/override-capacity`,
  `distribution.my-trips.view/deliver/collect`,
  `distribution.collections.view`. Distribution manager has the
  management set; warehouse manager/storekeeper view + load; finance
  manager sees collections; sales manager views trips. Sensitive
  operations are hash-chain audited; documents are idempotent.
- API under `/api/v1/distribution` (trips CRUD/assign/reorder/
  transition, stop load/deliver/fail/return/collect,
  assignable-orders, vehicle-returns, driver-balances, my-trips,
  my-balance), Persian errors.
- Frontend: Persian RTL trip planner (`frontend/src/TripsPage.tsx`)
  with capacity indicator, stop sequencing, per-stop
  load/deliver/fail/return/collect panels and driver balances, plus a
  mobile-friendly driver "سفرهای من" view with large touch actions;
  menu/actions are permission-gated and dates are Jalali.
- Migration `DistributionPhaseB` creates the trip/stop/collection
  tables, adds trip references to loadings/deliveries/returns/
  payments and product weight/volume/cold-chain columns, seeds the
  new permissions and updates the driver role matrix (removing its
  generic order permissions). Verified on real PostgreSQL including
  upgrading a Phase A database with existing data.
- Phase C builds on: `DriverCollection.Status`
  (`PendingHandover → HandedOver`), payments flagged
  `IsPendingTreasuryHandover`, vehicle-warehouse leftovers after trip
  completion, and `OnVehicle` returns awaiting warehouse receipt.

## Trip closing + reconciliation — Phase C

Design: `docs/design/distribution-fleet-fa.md` sections 5–7 and 11.
A `Completed` trip is operationally done but financially open; it
becomes `Closed` only through the closing checklist — manual
transition to `Closed` is rejected with 409 Persian.

- Closing checklist (`GET /api/v1/distribution/trips/{id}/closing`):
  stop counts, vehicle stock by batch (with expiry/expired flag),
  pending driver collections split cash/card/cheque, Persian blockers
  and `canClose`, past disposition/handover documents and the trip
  summary (orders, delivered/partial/failed, returns, collected by
  method, shortage quantity, distance, fuel). A trip cannot close
  with unexplained vehicle stock, unhanded collections or `OnVehicle`
  returns still awaiting quarantine receipt.
- Vehicle-stock disposition (`TripStockDispositions` + lines):
  return leftover stock to the main warehouse or quarantine
  (`POST .../vehicle-stock-return`, number `VRT-000001`,
  `distribution.trips.close`) as a paired transfer-out/transfer-in
  (or return-to-quarantine) movement per batch with the disposition
  as reference; expired batches cannot return to sellable main stock.
  Shortage (`POST .../shortage`, number `SHT-000001`,
  `distribution.shortages.approve`) needs a mandatory reason, records
  the approver from the token and posts an adjustment-out movement.
  Quantities above the vehicle balance are 409; both documents are
  idempotent and never edit balances directly.
- Driver handover (`DriverHandovers` + lines, number `HND-000001`,
  `POST .../handover`, `distribution.handovers.create`): cash/card
  collections post treasury ledger entries sourced from the same
  `CustomerPayment` (the customer balance already dropped at
  collection and is not double-counted), cheques are handed to
  finance and keep the existing cheque lifecycle (ledger entry only
  when the cheque clears). Handing over more than collected is
  rejected; handing over less needs a variance reason and posts a
  «کسری تحویل وجه راننده» expense document so the treasury balance
  reconciles to the actual cash. Each collection appears in exactly
  one handover (unique index); replays are idempotent and the driver
  balance reaches zero.
- Close (`POST .../close`, `distribution.trips.close`): records
  manual distance km and an optional fuel expense document (category
  «سوخت و حمل», paid from a chosen or default treasury account,
  linked on the trip), then sets `Closed` with closer identity and
  closing notes. Blocked closes return 409 with the checklist.
- Performance report (`GET /api/v1/distribution/reports/performance`,
  `distribution.reports.view`): per-driver and per-vehicle trips,
  closed trips, delivered/failed stops, success rate, collected
  total, shortage quantity, distance and fuel over a date range,
  with totals. Alerts (`GET /api/v1/distribution/alerts`): trip not
  completed from a previous day, vehicle stock leftover, driver cash
  not handed over and settled-but-unclosed trips, with configurable
  thresholds `Distribution:UnclosedTripAlertHours` (default 12) and
  `Distribution:PendingCollectionAlertHours` (default 24).
- Permissions: 4 new codes appended (catalog now 114):
  `distribution.trips.close`, `distribution.shortages.approve`,
  `distribution.handovers.create`, `distribution.reports.view`.
  Distribution manager has all four; warehouse manager returns stock
  and approves shortages; finance manager/operator receive handovers
  (manager also views reports); the driver has none of them.
  Sensitive operations are hash-chain audited.
- Frontend: Persian RTL closing panel in the trip detail
  (`frontend/src/TripsPage.tsx`) with checklist, per-batch return and
  shortage forms, handover form with variance handling, close form
  (km/fuel), performance report and distribution alerts; actions are
  permission-gated and dates are Jalali.
- Migration `DistributionPhaseC` creates the disposition/handover
  tables, adds closing columns to trips, seeds the new permissions,
  role-matrix rows and the variance expense category. Verified
  end-to-end on real PostgreSQL (66/66 HTTP checks) including
  upgrading a Phase B database with existing data (110 → 114
  permissions, trips/collections preserved).

## Production hardening — Phase A (production runtime)

A separate production Compose file runs the real production topology; the
development `docker-compose.yml` (Vite dev server) is unchanged.

```bash
cp .env.production.example .env.production   # fill in real secrets
chmod 600 .env.production
docker compose --env-file .env.production -f docker-compose.prod.yml up -d --build
```

- `web`: static React build served by nginx (unprivileged, non-root) with
  SPA fallback, `/api/` reverse proxy to the API, gzip, immutable caching
  for hashed `/assets/`, `no-cache` for `index.html`, and security headers
  including a CSP (Google Fonts allowed for Vazirmatn until the font is
  self-hosted). Published on `WEB_PORT` (default 80).
- `api`: `ASPNETCORE_ENVIRONMENT=Production` — Swagger is not registered
  (404), console logging is structured JSON with a per-request
  `X-Correlation-Id` (method/path/status/elapsed only; never headers,
  bodies, passwords or tokens), security headers on every response, HSTS
  on HTTPS responses, no `Server` header. The port is bound to
  `127.0.0.1:${API_PORT:-8080}` only; external traffic goes through nginx.
  `HASEB_TRUST_PROXY=true` in the production compose makes the API honor
  `X-Forwarded-For/Proto` from nginx (real client IP for rate limiting,
  HTTPS detection for the refresh cookie and HSTS). TLS itself is
  terminated by an outer proxy (deployment guide: Phase C); do not expose
  the plain-HTTP port to the internet.
- `db`: PostgreSQL 17 with healthcheck, no published port, on an internal
  network only the API can reach. Named volume `haseb_db_prod` is separate
  from the development volume. All services use `restart: unless-stopped`
  and json-file log rotation (3 × 10 MB).
- Fail-fast configuration: `POSTGRES_PASSWORD` and `HASEB_JWT_SIGNING_KEY`
  are required by Compose (`:?`) and by the API at startup; in Production
  the API also refuses to start when no user exists and the admin
  bootstrap variables are missing or invalid. Every variable is documented
  with Persian comments in `.env.production.example`. CORS is same-origin
  by default; `HASEB_CORS_ORIGINS` accepts an exact comma-separated origin
  list only (`*` or malformed origins stop startup).
- Health endpoints: `GET /health` (liveness, process only) and
  `GET /health/ready` (readiness, checks database connectivity with a 3 s
  timeout, returns 503 without internal detail when not ready). The API
  container healthcheck uses `/health/ready`; `web` waits for a healthy
  API and `api` waits for a healthy database.
- Rate limiting: login 10/min per IP (existing) plus refresh 60/min per IP.
- The legacy duplicate `backend/Haseb.Api.csproj` (and its stub
  `backend/Program.cs`) was removed; the test project and the API
  Dockerfile now reference `backend/Haseb.Api/Haseb.Api.csproj` directly.
  NuGet packages were updated within the .NET 10 line (EF Core Design and
  SQLite 10.0.16, Npgsql EF Core 10.0.4; JwtBearer/Identity/crypto pins
  already at 10.0.16, Swashbuckle 11.0.1). Frontend dependencies are pinned
  exactly in `package.json`/`package-lock.json` and installed with
  `npm ci` in the production image.
