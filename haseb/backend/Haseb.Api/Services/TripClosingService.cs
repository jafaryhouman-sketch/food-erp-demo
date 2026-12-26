using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// بستن سفر و تسویه (فاز C توزیع؛ سند طراحی distribution-fleet-fa
// بخش‌های ۵ و ۶). سفر تکمیل‌شده وقتی بسته می‌شود که موجودی خودرو صفر
// (برگشت به انبار اصلی/قرنطینه یا کسری سنددار با تأیید) و وصول راننده
// تحویل خزانه شده باشد (نقد/کارت با ردیف دفتر، چک تحویل مالی برای
// چرخه‌ی چک موجود). مانده‌ی مشتری در وصول کم شده است و تحویل وجه آن را
// دوباره کم نمی‌کند؛ ردیف دفتر مبدأ همان سند دریافت را دارد.

public record ClosingSettings(
    double UnclosedTripAlertHours = 12,
    double PendingCollectionAlertHours = 24);

public record VehicleStockLine(
    int ProductId, string ProductName, string Unit, int StockBatchId,
    string BatchCode, DateOnly? ExpiryDate, bool IsExpired,
    decimal Quantity);

public record TripClosingSummary(
    int Orders, int DeliveredStops, int PartialStops, int FailedStops,
    int ReturnsCount, decimal CollectedCash, decimal CollectedCard,
    decimal CollectedCheque, decimal CollectedTotal,
    decimal ShortageQuantity, decimal? DistanceKm, decimal FuelAmount);

public record TripClosingChecklist(
    DistributionTrip Trip,
    IReadOnlyList<VehicleStockLine> VehicleStock,
    IReadOnlyList<DriverCollection> PendingCollections,
    decimal PendingCash, decimal PendingCard, decimal PendingCheque,
    IReadOnlyList<string> Blockers, bool CanClose,
    IReadOnlyList<TripStockDisposition> Dispositions,
    IReadOnlyList<DriverHandover> Handovers,
    TripClosingSummary Summary)
{
    public decimal PendingTotal => PendingCash + PendingCard + PendingCheque;
}

public record StockDispositionLineRequest(
    int ProductId, int StockBatchId, decimal Quantity,
    string? Destination = null);

public record StockDispositionRequest(
    IReadOnlyList<StockDispositionLineRequest>? Lines = null,
    string? Reason = null, string? IdempotencyKey = null);

public record HandoverRequest(
    int? TreasuryAccountId = null, decimal? ActualAmount = null,
    string? VarianceReason = null, string? Notes = null,
    string? IdempotencyKey = null);

public record CloseTripRequest(
    decimal? DistanceKm = null, decimal? FuelAmount = null,
    int? FuelTreasuryAccountId = null, string? Notes = null,
    string? IdempotencyKey = null);

public record ClosingResult(
    TripResultStatus Status, DistributionTrip? Trip = null,
    TripStockDisposition? Disposition = null,
    DriverHandover? Handover = null,
    TripClosingChecklist? Checklist = null,
    IReadOnlyList<string>? Warnings = null, string? Error = null);

public record DriverPerformance(
    int DriverId, string DriverName, int Trips, int ClosedTrips,
    int Stops, int DeliveredStops, int FailedStops,
    decimal? SuccessRatePercent, decimal CollectedTotal,
    decimal ShortageQuantity, decimal DistanceKm, decimal FuelAmount);

public record VehiclePerformance(
    int VehicleId, string PlateNumber, int Trips, int ClosedTrips,
    int DeliveredStops, int FailedStops, decimal? SuccessRatePercent,
    decimal DistanceKm, decimal FuelAmount);

public record PerformanceReport(
    DateOnly From, DateOnly To,
    IReadOnlyList<DriverPerformance> Drivers,
    IReadOnlyList<VehiclePerformance> Vehicles,
    int Trips, int ClosedTrips, int DeliveredStops, int FailedStops,
    decimal? SuccessRatePercent, decimal CollectedTotal,
    decimal ShortageQuantity, decimal DistanceKm, decimal FuelAmount);

public record DistributionAlert(
    string Type, string TypeLabel, string Severity, string SeverityLabel,
    string Title, string Message, int? TripId, string? TripNumber,
    string? DriverName, string? VehiclePlate, decimal? Amount,
    double AgeHours);

public static class TripClosingService
{
    private const int TripLockNamespace = 727020;

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Fmt(decimal value) => value.ToString("0.###");

    private static ClosingResult Bad(string error) =>
        new(TripResultStatus.BadRequest, Error: error);

    private static ClosingResult Conflict(string error,
        DistributionTrip? trip = null) =>
        new(TripResultStatus.Conflict, trip, Error: error);

    private static async Task LockTripAsync(
        HasebDbContext db, int tripId, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { TripLockNamespace, tripId }, ct);
    }

    // ---- چک‌لیست بستن سفر ----

    public static async Task<List<VehicleStockLine>> VehicleStockLinesAsync(
        HasebDbContext db, int warehouseId, CancellationToken ct = default)
    {
        var balances = await db.InventoryBalances.AsNoTracking()
            .Include(b => b.Product).Include(b => b.StockBatch)
            .Where(b => b.WarehouseId == warehouseId && b.Quantity > 0)
            .OrderBy(b => b.ProductId)
            .ThenBy(b => b.StockBatch!.ExpiryDate)
            .ToListAsync(ct);
        return balances.Select(b => new VehicleStockLine(
            b.ProductId, b.Product!.Name, b.Product.Unit, b.StockBatchId,
            b.StockBatch!.BatchCode, b.StockBatch.ExpiryDate,
            InventoryService.IsExpired(b.StockBatch), b.Quantity)).ToList();
    }

    private static async Task<List<DriverCollection>>
        PendingCollectionsAsync(
            HasebDbContext db, int tripId, CancellationToken ct) =>
        await db.DriverCollections.AsNoTracking()
            .Include(c => c.Customer).Include(c => c.Driver)
            .Include(c => c.CustomerPayment)
            .Where(c => c.DistributionTripId == tripId
                && c.Status == DriverCollectionStatuses.PendingHandover
                && !c.CustomerPayment!.IsReversed)
            .OrderBy(c => c.CollectedAt).ThenBy(c => c.Id)
            .ToListAsync(ct);

    public static async Task<TripClosingSummary> SummaryAsync(
        HasebDbContext db, DistributionTrip trip,
        CancellationToken ct = default)
    {
        var stops = trip.Stops
            .Where(s => s.Status != TripStopStatuses.Cancelled).ToList();
        var collections = await db.DriverCollections.AsNoTracking()
            .Include(c => c.CustomerPayment)
            .Where(c => c.DistributionTripId == trip.Id
                && !c.CustomerPayment!.IsReversed)
            .ToListAsync(ct);
        var returns = await db.SalesReturns.AsNoTracking()
            .CountAsync(r => r.DistributionTripId == trip.Id, ct);
        var shortage = await db.TripStockDispositionLines.AsNoTracking()
            .Where(l => l.TripStockDisposition!.DistributionTripId == trip.Id
                && l.TripStockDisposition.Type
                    == TripStockDispositionTypes.Shortage)
            .SumAsync(l => (decimal?)l.Quantity, ct) ?? 0;
        var fuel = trip.FuelExpenseDocumentId is null
            ? 0m
            : await db.FinancialDocuments.AsNoTracking()
                .Where(d => d.Id == trip.FuelExpenseDocumentId)
                .Select(d => (decimal?)d.Amount)
                .SingleOrDefaultAsync(ct) ?? 0m;
        decimal ByMethod(string method) => collections
            .Where(c => c.Method == method).Sum(c => c.Amount);
        return new TripClosingSummary(
            stops.Count,
            stops.Count(s => s.Status == TripStopStatuses.Delivered),
            stops.Count(s => s.Status
                == TripStopStatuses.PartiallyDelivered),
            stops.Count(s => s.Status == TripStopStatuses.Failed),
            returns,
            ByMethod(PaymentMethods.Cash), ByMethod(PaymentMethods.Card),
            ByMethod(PaymentMethods.Cheque),
            collections.Sum(c => c.Amount),
            shortage, trip.DistanceKm, fuel);
    }

    public static async Task<ClosingResult> ChecklistAsync(
        HasebDbContext db, int tripId, CancellationToken ct = default)
    {
        var trip = await TripService.LoadTripAsync(db, tripId, ct);
        if (trip is null)
            return new ClosingResult(TripResultStatus.NotFound,
                Error: "سفر پیدا نشد.");
        return new ClosingResult(TripResultStatus.Ok, trip,
            Checklist: await BuildChecklistAsync(db, trip, ct));
    }

    private static async Task<TripClosingChecklist> BuildChecklistAsync(
        HasebDbContext db, DistributionTrip trip, CancellationToken ct)
    {
        var stock = await VehicleStockLinesAsync(
            db, trip.Vehicle!.WarehouseId, ct);
        var pending = await PendingCollectionsAsync(db, trip.Id, ct);
        var dispositions = await db.TripStockDispositions.AsNoTracking()
            .Include(d => d.Lines).ThenInclude(l => l.Product)
            .Include(d => d.Lines).ThenInclude(l => l.StockBatch)
            .Where(d => d.DistributionTripId == trip.Id)
            .OrderBy(d => d.Id).ToListAsync(ct);
        var handovers = await db.DriverHandovers.AsNoTracking()
            .Include(h => h.TreasuryAccount)
            .Include(h => h.Lines)
            .Where(h => h.DistributionTripId == trip.Id)
            .OrderBy(h => h.Id).ToListAsync(ct);
        var blockers = new List<string>();
        if (trip.Status == TripStatuses.Closed)
            blockers.Add("این سفر قبلاً بسته و تسویه شده است.");
        else if (trip.Status != TripStatuses.Completed)
            blockers.Add(
                $"سفر هنوز تکمیل نشده است (وضعیت: {TripStatuses.Label(trip.Status)})؛ بستن سفر پس از تکمیل همه‌ی توقف‌هاست.");
        if (stock.Count > 0)
            blockers.Add(
                "روی خودرو هنوز کالا مانده است: "
                + string.Join("، ", stock.Select(s =>
                    $"{s.ProductName} بچ {s.BatchCode}: {Fmt(s.Quantity)} {s.Unit}"))
                + "؛ آن را به انبار برگردانید یا کسری سنددار ثبت کنید.");
        var pendingTotal = pending.Sum(c => c.Amount);
        if (pendingTotal > 0)
            blockers.Add(
                $"وصول تحویل‌نشده‌ی راننده {Fmt(pendingTotal)} تومان است؛ وجه و چک باید به خزانه/مالی تحویل شود.");
        var onVehicleReturns = await db.SalesReturns.AsNoTracking()
            .CountAsync(r => r.DistributionTripId == trip.Id
                && r.Status == SalesReturnStatuses.OnVehicle, ct);
        if (onVehicleReturns > 0)
            blockers.Add(
                $"{onVehicleReturns} مرجوعی روی خودرو هنوز دریافت قرنطینه نشده است؛ اول دریافت مرجوعی خودرو را ثبت کنید.");
        decimal PendingBy(string method) => pending
            .Where(c => c.Method == method).Sum(c => c.Amount);
        return new TripClosingChecklist(
            trip, stock, pending,
            PendingBy(PaymentMethods.Cash), PendingBy(PaymentMethods.Card),
            PendingBy(PaymentMethods.Cheque),
            blockers,
            trip.Status == TripStatuses.Completed && blockers.Count == 0,
            dispositions, handovers,
            await SummaryAsync(db, trip, ct));
    }

    // ---- تعیین‌تکلیف موجودی خودرو: برگشت یا کسری ----

    public static async Task<ClosingResult> DisposeVehicleStockAsync(
        HasebDbContext db, int tripId, StockDispositionRequest input,
        bool shortage, ActorContext? actor,
        CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        var reason = Trimmed(input.Reason);
        if (shortage && reason is null)
            return Bad("برای ثبت کسری موجودی خودرو دلیل الزامی است.");
        var lines = (input.Lines ?? Array.Empty<StockDispositionLineRequest>())
            .Where(l => l.Quantity > 0).ToList();
        if (lines.Count == 0)
            return Bad("حداقل یک ردیف با مقدار مثبت برای تعیین‌تکلیف موجودی خودرو لازم است.");
        if (lines.GroupBy(l => (l.ProductId, l.StockBatchId)).Any(g =>
                g.Count() > 1))
            return Bad("هر بچ کالا در سند تعیین‌تکلیف فقط یک ردیف می‌تواند داشته باشد.");
        foreach (var line in lines)
        {
            if (shortage)
                continue;
            var destination = Trimmed(line.Destination)
                ?? TripStockDestinations.Main;
            if (destination is not (TripStockDestinations.Main
                    or TripStockDestinations.Quarantine))
                return Bad("مقصد برگشت موجودی خودرو باید انبار اصلی یا قرنطینه باشد.");
        }
        if (key is not null)
        {
            var replay = await LoadDispositionByKeyAsync(db, key, ct);
            if (replay is not null)
            {
                if (replay.DistributionTripId != tripId
                    || (replay.Type
                            == TripStockDispositionTypes.Shortage)
                        != shortage)
                    return Bad(
                        "این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                return new ClosingResult(TripResultStatus.Replayed,
                    await TripService.LoadTripAsync(db, tripId, ct),
                    Disposition: replay);
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockTripAsync(db, tripId, ct);
        db.ChangeTracker.Clear();
        var trip = await TripService.LoadTripAsync(db, tripId, ct);
        if (trip is null)
            return new ClosingResult(TripResultStatus.NotFound,
                Error: "سفر پیدا نشد.");
        if (trip.Status != TripStatuses.Completed)
            return Conflict(
                $"تعیین‌تکلیف موجودی خودرو فقط برای سفر تکمیل‌شده و بسته‌نشده ممکن است؛ وضعیت سفر «{TripStatuses.Label(trip.Status)}» است.",
                trip);
        var vehicleWarehouse = trip.Vehicle!.Warehouse!;
        var mainWarehouse = await InventoryService.ResolveTypedWarehouseAsync(
            db, null, WarehouseTypes.Main, "MAIN", ct);
        var quarantineWarehouse =
            await InventoryService.ResolveTypedWarehouseAsync(
                db, null, WarehouseTypes.Quarantine, "QUARANTINE", ct);
        if (!shortage && (mainWarehouse is null
                || quarantineWarehouse is null))
            return Conflict(
                "انبار اصلی یا قرنطینه‌ی مقصد برگشت پیدا نشد؛ با مدیر انبار هماهنگ کنید.",
                trip);

        var pairs = new List<(int, int)>();
        foreach (var line in lines)
        {
            pairs.Add((vehicleWarehouse.Id, line.ProductId));
            if (!shortage)
            {
                pairs.Add((mainWarehouse!.Id, line.ProductId));
                pairs.Add((quarantineWarehouse!.Id, line.ProductId));
            }
        }
        await InventoryService.LockWarehouseProductsAsync(db, pairs, ct);
        db.ChangeTracker.Clear();
        trip = await TripService.LoadTripAsync(db, tripId, ct);
        vehicleWarehouse = trip!.Vehicle!.Warehouse!;
        // انبارهای مقصد پس از پاک‌سازی ردیاب دوباره خوانده می‌شوند تا
        // موجودیت جداشده به‌عنوان انبار تازه درج نشود.
        if (mainWarehouse is not null)
            mainWarehouse = await db.Warehouses
                .SingleAsync(w => w.Id == mainWarehouse.Id, ct);
        if (quarantineWarehouse is not null)
            quarantineWarehouse = await db.Warehouses
                .SingleAsync(w => w.Id == quarantineWarehouse.Id, ct);

        var disposition = new TripStockDisposition
        {
            DistributionTripId = trip.Id,
            Type = shortage
                ? TripStockDispositionTypes.Shortage
                : TripStockDispositionTypes.VehicleReturn,
            Reason = reason,
            ApprovedByUserId = shortage ? actor?.UserId : null,
            CreatedByUserId = actor?.UserId,
            IdempotencyKey = key
        };
        db.TripStockDispositions.Add(disposition);
        await db.SaveChangesAsync(ct);
        disposition.DocumentNumber =
            $"{(shortage ? "SHT" : "VRT")}-{disposition.Id:D6}";

        foreach (var line in lines)
        {
            var product = await db.Products
                .SingleOrDefaultAsync(p => p.Id == line.ProductId, ct);
            var batch = await db.StockBatches
                .SingleOrDefaultAsync(b => b.Id == line.StockBatchId
                    && b.ProductId == line.ProductId, ct);
            if (product is null || batch is null)
                return Bad("کالا یا بچ ردیف تعیین‌تکلیف پیدا نشد.");
            var vehicleBalance = await db.InventoryBalances
                .SingleOrDefaultAsync(b =>
                    b.WarehouseId == vehicleWarehouse.Id
                    && b.ProductId == line.ProductId
                    && b.StockBatchId == line.StockBatchId, ct);
            var available = (vehicleBalance?.Quantity ?? 0)
                - (vehicleBalance?.ReservedQuantity ?? 0);
            if (line.Quantity > available)
                return Conflict(
                    $"مقدار تعیین‌تکلیف «{product.Name}» بچ {batch.BatchCode} از موجودی خودرو بیشتر است: روی خودرو {Fmt(available)} {product.Unit} هست و {Fmt(line.Quantity)} ثبت شده است.",
                    trip);
            var destination = shortage
                ? TripStockDestinations.Shortage
                : Trimmed(line.Destination) ?? TripStockDestinations.Main;
            if (!shortage && destination == TripStockDestinations.Main
                && InventoryService.IsExpired(batch))
                return Bad(
                    $"بچ {batch.BatchCode} کالای «{product.Name}» منقضی است و به انبار اصلی (قابل فروش) برنمی‌گردد؛ مقصد را قرنطینه انتخاب کنید یا کسری/ضایعات ثبت کنید.");
            var destWarehouse = shortage
                ? null
                : destination == TripStockDestinations.Quarantine
                    ? quarantineWarehouse!
                    : mainWarehouse!;

            vehicleBalance!.Quantity -= line.Quantity;
            vehicleBalance.UpdatedAt = DateTime.UtcNow;
            var outMovement = InventoryService.NewMovement(
                product, vehicleWarehouse, batch, "out",
                shortage
                    ? MovementTypes.AdjustmentOut
                    : MovementTypes.TransferOut,
                line.Quantity, vehicleBalance.Quantity,
                shortage
                    ? $"کسری موجودی خودرو در بستن سفر {trip.TripNumber}: {reason}"
                    : $"برگشت موجودی خودروی سفر {trip.TripNumber} به {TripStockDestinations.Label(destination)}",
                line.Quantity, product.Unit, null);
            outMovement.ReferenceType = "TripStockDisposition";
            outMovement.ReferenceId = disposition.Id;
            outMovement.CreatedByUserId = actor?.UserId;
            db.StockMovements.Add(outMovement);
            await db.SaveChangesAsync(ct);

            StockMovement? inMovement = null;
            if (destWarehouse is not null)
            {
                var destBalance = await InventoryService.EnsureBalanceAsync(
                    db, destWarehouse.Id, product.Id, batch.Id, ct);
                destBalance.Quantity += line.Quantity;
                destBalance.UpdatedAt = DateTime.UtcNow;
                inMovement = InventoryService.NewMovement(
                    product, destWarehouse, batch, "in",
                    destination == TripStockDestinations.Quarantine
                        ? MovementTypes.ReturnToQuarantine
                        : MovementTypes.TransferIn,
                    line.Quantity, destBalance.Quantity,
                    $"برگشت از خودروی سفر {trip.TripNumber} به {TripStockDestinations.Label(destination)}",
                    line.Quantity, product.Unit, null);
                inMovement.ReferenceType = "TripStockDisposition";
                inMovement.ReferenceId = disposition.Id;
                inMovement.CreatedByUserId = actor?.UserId;
                db.StockMovements.Add(inMovement);
                await db.SaveChangesAsync(ct);
                if (destination == TripStockDestinations.Main)
                    await InventoryService.SyncLegacyInventoryAsync(
                        db, product.Id, ct);
            }
            disposition.Lines.Add(new TripStockDispositionLine
            {
                ProductId = product.Id,
                StockBatchId = batch.Id,
                Quantity = line.Quantity,
                Destination = destination,
                DestinationWarehouseId = destWarehouse?.Id,
                OutMovementId = outMovement.Id,
                InMovementId = inMovement?.Id
            });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var fresh = await TripService.LoadTripAsync(db, tripId, ct);
        return new ClosingResult(TripResultStatus.Created, fresh,
            Disposition: await LoadDispositionAsync(db, disposition.Id, ct),
            Checklist: await BuildChecklistAsync(db, fresh!, ct));
    }

    private static async Task<TripStockDisposition?> LoadDispositionAsync(
        HasebDbContext db, int id, CancellationToken ct) =>
        await db.TripStockDispositions.AsNoTracking()
            .Include(d => d.Lines).ThenInclude(l => l.Product)
            .Include(d => d.Lines).ThenInclude(l => l.StockBatch)
            .SingleOrDefaultAsync(d => d.Id == id, ct);

    private static async Task<TripStockDisposition?>
        LoadDispositionByKeyAsync(
            HasebDbContext db, string key, CancellationToken ct) =>
        await db.TripStockDispositions.AsNoTracking()
            .Include(d => d.Lines).ThenInclude(l => l.Product)
            .Include(d => d.Lines).ThenInclude(l => l.StockBatch)
            .SingleOrDefaultAsync(d => d.IdempotencyKey == key, ct);

    // ---- تحویل وجه و چک راننده به خزانه ----

    private static async Task<FinanceCategory> EnsureCategoryAsync(
        HasebDbContext db, string name, CancellationToken ct)
    {
        var category = await db.FinanceCategories
            .SingleOrDefaultAsync(c =>
                c.Kind == FinanceCategoryKinds.Expense && c.Name == name, ct);
        if (category is not null)
            return category;
        category = new FinanceCategory
        {
            Kind = FinanceCategoryKinds.Expense, Name = name,
            IsActive = true, IsSystem = true, SortOrder = 90
        };
        db.FinanceCategories.Add(category);
        await db.SaveChangesAsync(ct);
        return category;
    }

    // سند هزینه‌ی داخلی (کسری وجه / سوخت) با ردیف دفتر، داخل تراکنش
    // جاری؛ معادل CreateDocumentAsync خزانه ولی بدون تراکنش جدا.
    private static async Task<(FinancialDocument? Document, string? Error)>
        PostExpenseDocumentAsync(
            HasebDbContext db, TreasuryAccount account, decimal amount,
            string categoryName, string reference, string notes,
            string? idempotencyKey, ActorContext? actor,
            CancellationToken ct, bool allowNegative = false)
    {
        var category = await EnsureCategoryAsync(db, categoryName, ct);
        var document = new FinancialDocument
        {
            Type = FinancialDocumentTypes.Expense,
            Status = FinancialDocumentStatuses.Finalized,
            TreasuryAccountId = account.Id,
            FinanceCategoryId = category.Id,
            Amount = FinanceService.Money(amount),
            DocumentDate = DateTime.UtcNow,
            Reference = reference,
            Notes = notes,
            CreatedByUserId = actor?.UserId,
            IdempotencyKey = idempotencyKey
        };
        db.FinancialDocuments.Add(document);
        await db.SaveChangesAsync(ct);
        document.DocumentNumber = $"EXP-{document.Id:D6}";
        var (entry, error) = await FinanceService.PostEntryAsync(
            db, account, FinancialEntryTypes.Expense,
            FinancialEntrySourceTypes.FinancialDocument, document.Id,
            document.DocumentNumber, -document.Amount,
            document.DocumentDate, notes, ct,
            financialDocumentId: document.Id,
            financeCategoryId: category.Id, actor: actor,
            // کسری وجه از وجه تحویل‌شده کم می‌شود و نباید به‌خاطر مانده‌ی
            // قبلی حساب گیر کند؛ هزینه‌ی سوخت قاعده‌ی مانده‌ی منفی را دارد.
            allowNegativeOverride: allowNegative);
        if (error is not null)
            return (null, error);
        await db.SaveChangesAsync(ct);
        return (document, null);
    }

    public static async Task<ClosingResult> HandoverAsync(
        HasebDbContext db, int tripId, HandoverRequest input,
        ActorContext? actor, CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.ActualAmount is < 0)
            return Bad("مبلغ واقعی تحویل وجه نمی‌تواند منفی باشد.");
        if (key is not null)
        {
            var replay = await LoadHandoverByKeyAsync(db, key, ct);
            if (replay is not null)
            {
                if (replay.DistributionTripId != tripId)
                    return Bad(
                        "این کلید Idempotency قبلاً برای سند دیگری استفاده شده است.");
                return new ClosingResult(TripResultStatus.Replayed,
                    await TripService.LoadTripAsync(db, tripId, ct),
                    Handover: replay);
            }
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockTripAsync(db, tripId, ct);
        db.ChangeTracker.Clear();
        var trip = await TripService.LoadTripAsync(db, tripId, ct);
        if (trip is null)
            return new ClosingResult(TripResultStatus.NotFound,
                Error: "سفر پیدا نشد.");
        if (trip.Status != TripStatuses.Completed)
            return Conflict(
                $"تحویل وجه راننده فقط برای سفر تکمیل‌شده و بسته‌نشده ممکن است؛ وضعیت سفر «{TripStatuses.Label(trip.Status)}» است.",
                trip);
        var pending = await db.DriverCollections
            .Include(c => c.CustomerPayment)
            .Where(c => c.DistributionTripId == trip.Id
                && c.Status == DriverCollectionStatuses.PendingHandover
                && !c.CustomerPayment!.IsReversed)
            .OrderBy(c => c.CollectedAt).ThenBy(c => c.Id)
            .ToListAsync(ct);
        if (pending.Count == 0)
            return Conflict(
                "وصول تحویل‌نشده‌ای برای این سفر نیست؛ وجه قبلاً تحویل شده یا وصولی ثبت نشده است.",
                trip);
        var cashCard = pending
            .Where(c => c.Method != PaymentMethods.Cheque).ToList();
        var cheques = pending
            .Where(c => c.Method == PaymentMethods.Cheque).ToList();
        var expected = FinanceService.Money(cashCard.Sum(c => c.Amount));
        var actual = FinanceService.Money(input.ActualAmount ?? expected);
        if (actual > expected)
            return Bad(
                $"مبلغ تحویل ({Fmt(actual)} تومان) از وصول نقد/کارت راننده ({Fmt(expected)} تومان) بیشتر است؛ تحویل بیشتر از وصول ثبت نمی‌شود.");
        var variance = FinanceService.Money(expected - actual);
        var varianceReason = Trimmed(input.VarianceReason);
        if (variance > 0 && varianceReason is null)
            return Bad(
                $"تحویل وجه {Fmt(variance)} تومان کمتر از وصول راننده است؛ برای کسری وجه دلیل الزامی است.");

        TreasuryAccount? account = null;
        if (cashCard.Count > 0)
        {
            var (resolved, accountError) =
                await FinanceService.ResolveAndLockAccountAsync(
                    db, input.TreasuryAccountId, ct);
            if (accountError is not null)
                return new ClosingResult(
                    accountError.Status == FinanceStatus.NotFound
                        ? TripResultStatus.NotFound
                        : TripResultStatus.Conflict,
                    trip, Error: accountError.Error);
            account = resolved;
        }

        var handover = new DriverHandover
        {
            DistributionTripId = trip.Id,
            DriverId = trip.DriverId,
            TreasuryAccountId = account?.Id,
            ExpectedCashCardAmount = expected,
            ActualAmount = actual,
            VarianceAmount = variance,
            VarianceReason = varianceReason,
            ChequeAmount = FinanceService.Money(
                cheques.Sum(c => c.Amount)),
            Notes = Trimmed(input.Notes),
            CreatedByUserId = actor?.UserId,
            IdempotencyKey = key
        };
        db.DriverHandovers.Add(handover);
        await db.SaveChangesAsync(ct);
        handover.HandoverNumber = $"HND-{handover.Id:D6}";

        foreach (var collection in pending)
        {
            var payment = collection.CustomerPayment!;
            int? entryId = null;
            if (collection.Method != PaymentMethods.Cheque)
            {
                // ردیف دفتر با مبدأ همان سند دریافت؛ مانده‌ی مشتری در
                // وصول کم شده و اینجا دوباره کم نمی‌شود.
                var (entry, entryError) = await FinanceService.PostEntryAsync(
                    db, account!, FinancialEntryTypes.CustomerReceipt,
                    FinancialEntrySourceTypes.CustomerPayment, payment.Id,
                    payment.PaymentNumber, collection.Amount,
                    DateTime.UtcNow,
                    $"تحویل وجه راننده سفر {trip.TripNumber} ({collection.CollectionNumber})",
                    ct, customerId: collection.CustomerId, actor: actor);
                if (entryError is not null)
                    return Conflict(entryError, trip);
                entryId = entry!.Id;
                payment.TreasuryAccountId = account!.Id;
            }
            // چک تحویل مالی شد؛ ردیف دفترش هنگام وصول چک ساخته می‌شود.
            payment.IsPendingTreasuryHandover = false;
            collection.Status = DriverCollectionStatuses.HandedOver;
            collection.HandedOverAt = DateTime.UtcNow;
            collection.HandedOverByUserId = actor?.UserId;
            collection.TreasuryAccountId = account?.Id;
            handover.Lines.Add(new DriverHandoverLine
            {
                DriverCollectionId = collection.Id,
                Amount = collection.Amount,
                Method = collection.Method,
                FinancialEntryId = entryId
            });
        }
        if (variance > 0)
        {
            var (document, documentError) = await PostExpenseDocumentAsync(
                db, account!, variance, "کسری تحویل وجه راننده",
                handover.HandoverNumber,
                $"کسری تحویل وجه راننده در سفر {trip.TripNumber}: {varianceReason}",
                key is null ? null : $"handover-variance-{key}",
                actor, ct, allowNegative: true);
            if (documentError is not null)
                return Conflict(documentError, trip);
            handover.VarianceExpenseDocumentId = document!.Id;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var fresh = await TripService.LoadTripAsync(db, tripId, ct);
        return new ClosingResult(TripResultStatus.Created, fresh,
            Handover: await LoadHandoverAsync(db, handover.Id, ct),
            Checklist: await BuildChecklistAsync(db, fresh!, ct));
    }

    private static async Task<DriverHandover?> LoadHandoverAsync(
        HasebDbContext db, int id, CancellationToken ct) =>
        await db.DriverHandovers.AsNoTracking()
            .Include(h => h.TreasuryAccount).Include(h => h.Lines)
            .SingleOrDefaultAsync(h => h.Id == id, ct);

    private static async Task<DriverHandover?> LoadHandoverByKeyAsync(
        HasebDbContext db, string key, CancellationToken ct) =>
        await db.DriverHandovers.AsNoTracking()
            .Include(h => h.TreasuryAccount).Include(h => h.Lines)
            .SingleOrDefaultAsync(h => h.IdempotencyKey == key, ct);

    // ---- بستن سفر ----

    public static async Task<ClosingResult> CloseAsync(
        HasebDbContext db, int tripId, CloseTripRequest input,
        ActorContext? actor, CancellationToken ct = default)
    {
        var keyError = InventoryService.ValidateIdempotencyKey(
            input.IdempotencyKey, out var key);
        if (keyError is not null)
            return Bad(keyError);
        if (input.DistanceKm is < 0)
            return Bad("کیلومتر سفر نمی‌تواند منفی باشد.");
        if (input.FuelAmount is < 0)
            return Bad("مبلغ سوخت نمی‌تواند منفی باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockTripAsync(db, tripId, ct);
        db.ChangeTracker.Clear();
        var trip = await TripService.LoadTripAsync(db, tripId, ct);
        if (trip is null)
            return new ClosingResult(TripResultStatus.NotFound,
                Error: "سفر پیدا نشد.");
        if (trip.Status == TripStatuses.Closed)
        {
            if (key is not null && trip.CloseIdempotencyKey == key)
                return new ClosingResult(TripResultStatus.Replayed, trip,
                    Checklist: await BuildChecklistAsync(db, trip, ct));
            return Conflict(
                $"سفر {trip.TripNumber} قبلاً بسته و تسویه شده است.", trip);
        }
        var checklist = await BuildChecklistAsync(db, trip, ct);
        if (!checklist.CanClose)
            return new ClosingResult(TripResultStatus.Conflict, trip,
                Checklist: checklist,
                Error: "سفر هنوز قابل بستن نیست: "
                    + string.Join(" ", checklist.Blockers));

        if (input.FuelAmount is > 0)
        {
            var (account, accountError) =
                await FinanceService.ResolveAndLockAccountAsync(
                    db, input.FuelTreasuryAccountId, ct);
            if (accountError is not null)
                return new ClosingResult(
                    accountError.Status == FinanceStatus.NotFound
                        ? TripResultStatus.NotFound
                        : TripResultStatus.Conflict,
                    trip, Error: accountError.Error);
            var (document, documentError) = await PostExpenseDocumentAsync(
                db, account!, input.FuelAmount.Value, "سوخت و حمل",
                trip.TripNumber,
                $"هزینه‌ی سوخت سفر {trip.TripNumber} (خودرو {trip.Vehicle!.PlateNumber})",
                key is null ? null : $"trip-fuel-{key}", actor, ct);
            if (documentError is not null)
                return Conflict(documentError, trip);
            trip.FuelExpenseDocumentId = document!.Id;
        }
        trip.DistanceKm = input.DistanceKm;
        trip.ClosingNotes = Trimmed(input.Notes);
        trip.ClosedAt = DateTime.UtcNow;
        trip.ClosedByUserId = actor?.UserId;
        trip.CloseIdempotencyKey = key;
        trip.Status = TripStatuses.Closed;
        trip.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        var fresh = await TripService.LoadTripAsync(db, tripId, ct);
        return new ClosingResult(TripResultStatus.Ok, fresh,
            Checklist: await BuildChecklistAsync(db, fresh!, ct));
    }

    // ---- گزارش عملکرد راننده و خودرو ----

    public static async Task<PerformanceReport> PerformanceAsync(
        HasebDbContext db, DateOnly from, DateOnly to,
        CancellationToken ct = default)
    {
        var trips = await db.DistributionTrips.AsNoTracking()
            .Include(t => t.Driver).Include(t => t.Vehicle)
            .Include(t => t.Stops)
            .Where(t => t.TripDate >= from && t.TripDate <= to
                && t.Status != TripStatuses.Cancelled)
            .ToListAsync(ct);
        var tripIds = trips.Select(t => t.Id).ToList();
        var collections = await db.DriverCollections.AsNoTracking()
            .Include(c => c.CustomerPayment)
            .Where(c => tripIds.Contains(c.DistributionTripId)
                && !c.CustomerPayment!.IsReversed)
            .ToListAsync(ct);
        var shortages = await db.TripStockDispositionLines.AsNoTracking()
            .Include(l => l.TripStockDisposition)
            .Where(l => tripIds.Contains(
                    l.TripStockDisposition!.DistributionTripId)
                && l.TripStockDisposition.Type
                    == TripStockDispositionTypes.Shortage)
            .ToListAsync(ct);
        var fuelDocumentIds = trips
            .Where(t => t.FuelExpenseDocumentId is not null)
            .Select(t => t.FuelExpenseDocumentId!.Value).ToList();
        var fuelAmounts = await db.FinancialDocuments.AsNoTracking()
            .Where(d => fuelDocumentIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.Amount, ct);
        decimal FuelOf(DistributionTrip trip) =>
            trip.FuelExpenseDocumentId is not null
            && fuelAmounts.TryGetValue(trip.FuelExpenseDocumentId.Value,
                out var amount) ? amount : 0m;
        static (int Delivered, int Failed) StopCounts(
            IEnumerable<DistributionTrip> group)
        {
            var stops = group.SelectMany(t => t.Stops)
                .Where(s => s.Status != TripStopStatuses.Cancelled).ToList();
            return (stops.Count(s => s.Status
                        is TripStopStatuses.Delivered
                        or TripStopStatuses.PartiallyDelivered),
                stops.Count(s => s.Status == TripStopStatuses.Failed));
        }
        static decimal? SuccessRate(int delivered, int failed) =>
            delivered + failed == 0
                ? null
                : Math.Round(100m * delivered / (delivered + failed), 2);

        var drivers = trips.GroupBy(t => t.DriverId).Select(group =>
        {
            var groupTrips = group.ToList();
            var (delivered, failed) = StopCounts(groupTrips);
            var groupIds = groupTrips.Select(t => t.Id).ToHashSet();
            return new DriverPerformance(
                group.Key, groupTrips[0].Driver!.FullName,
                groupTrips.Count,
                groupTrips.Count(t => t.Status == TripStatuses.Closed),
                groupTrips.Sum(t => t.Stops.Count(s =>
                    s.Status != TripStopStatuses.Cancelled)),
                delivered, failed, SuccessRate(delivered, failed),
                collections.Where(c => groupIds.Contains(
                    c.DistributionTripId)).Sum(c => c.Amount),
                shortages.Where(l => groupIds.Contains(
                    l.TripStockDisposition!.DistributionTripId))
                    .Sum(l => l.Quantity),
                groupTrips.Sum(t => t.DistanceKm ?? 0),
                groupTrips.Sum(FuelOf));
        }).OrderByDescending(d => d.Trips).ThenBy(d => d.DriverName)
            .ToList();
        var vehicles = trips.GroupBy(t => t.VehicleId).Select(group =>
        {
            var groupTrips = group.ToList();
            var (delivered, failed) = StopCounts(groupTrips);
            return new VehiclePerformance(
                group.Key, groupTrips[0].Vehicle!.PlateNumber,
                groupTrips.Count,
                groupTrips.Count(t => t.Status == TripStatuses.Closed),
                delivered, failed, SuccessRate(delivered, failed),
                groupTrips.Sum(t => t.DistanceKm ?? 0),
                groupTrips.Sum(FuelOf));
        }).OrderByDescending(v => v.Trips).ThenBy(v => v.PlateNumber)
            .ToList();
        var (totalDelivered, totalFailed) = StopCounts(trips);
        return new PerformanceReport(
            from, to, drivers, vehicles, trips.Count,
            trips.Count(t => t.Status == TripStatuses.Closed),
            totalDelivered, totalFailed,
            SuccessRate(totalDelivered, totalFailed),
            collections.Sum(c => c.Amount),
            shortages.Sum(l => l.Quantity),
            trips.Sum(t => t.DistanceKm ?? 0), trips.Sum(FuelOf));
    }

    // ---- هشدارهای توزیع ----

    public static async Task<List<DistributionAlert>> AlertsAsync(
        HasebDbContext db, ClosingSettings settings,
        CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        var alerts = new List<DistributionAlert>();

        // سفر حرکت‌کرده/در مسیر که روزش گذشته و هنوز تکمیل نشده است.
        var openTrips = await db.DistributionTrips.AsNoTracking()
            .Include(t => t.Driver).Include(t => t.Vehicle)
            .Where(t => (t.Status == TripStatuses.Departed
                    || t.Status == TripStatuses.InProgress)
                && t.TripDate < today)
            .OrderBy(t => t.TripDate).ToListAsync(ct);
        foreach (var trip in openTrips)
        {
            var age = (now - trip.TripDate.ToDateTime(TimeOnly.MinValue,
                DateTimeKind.Utc)).TotalHours;
            alerts.Add(new DistributionAlert(
                "TripNotCompleted", "سفر تکمیل‌نشده‌ی روز گذشته",
                "Critical", "بحرانی",
                $"سفر {trip.TripNumber} هنوز تکمیل نشده است",
                $"سفر {trip.TripNumber} راننده {trip.Driver!.FullName} با خودرو {trip.Vehicle!.PlateNumber} از {trip.TripDate} در وضعیت «{TripStatuses.Label(trip.Status)}» مانده است؛ تحویل توقف‌ها یا تکمیل سفر را ثبت کنید.",
                trip.Id, trip.TripNumber, trip.Driver.FullName,
                trip.Vehicle.PlateNumber, null, Math.Round(age, 1)));
        }

        // سفر تکمیل‌شده‌ی بسته‌نشده: موجودی خودرو یا وجه راننده مانده.
        var completed = await db.DistributionTrips.AsNoTracking()
            .Include(t => t.Driver).Include(t => t.Vehicle)
            .Where(t => t.Status == TripStatuses.Completed
                && t.CompletedAt != null
                && t.CompletedAt
                    < now.AddHours(-settings.UnclosedTripAlertHours))
            .OrderBy(t => t.CompletedAt).ToListAsync(ct);
        foreach (var trip in completed)
        {
            var age = (now - trip.CompletedAt!.Value).TotalHours;
            var stock = await VehicleStockLinesAsync(
                db, trip.Vehicle!.WarehouseId, ct);
            var pending = await PendingCollectionsAsync(db, trip.Id, ct);
            var pendingTotal = pending.Sum(c => c.Amount);
            if (stock.Count > 0)
                alerts.Add(new DistributionAlert(
                    "VehicleStockLeftover", "موجودی باقی‌مانده روی خودرو",
                    "Warning", "هشدار",
                    $"روی خودروی سفر {trip.TripNumber} کالا مانده است",
                    "کالای باقی‌مانده: " + string.Join("، ", stock.Select(
                        s => $"{s.ProductName} بچ {s.BatchCode}: {Fmt(s.Quantity)} {s.Unit}"))
                    + "؛ برگشت به انبار یا کسری سنددار ثبت و سفر را ببندید.",
                    trip.Id, trip.TripNumber, trip.Driver!.FullName,
                    trip.Vehicle.PlateNumber, null, Math.Round(age, 1)));
            if (pendingTotal > 0)
            {
                var oldest = pending.Min(c => c.CollectedAt);
                var collectionAge = (now - oldest).TotalHours;
                if (collectionAge >= settings.PendingCollectionAlertHours)
                    alerts.Add(new DistributionAlert(
                        "DriverCashNotHandedOver",
                        "وجه راننده تحویل خزانه نشده",
                        "Critical", "بحرانی",
                        $"وصول سفر {trip.TripNumber} نزد راننده مانده است",
                        $"مبلغ {Fmt(pendingTotal)} تومان وصول راننده {trip.Driver!.FullName} از سفر {trip.TripNumber} هنوز به خزانه/مالی تحویل نشده است.",
                        trip.Id, trip.TripNumber, trip.Driver.FullName,
                        trip.Vehicle.PlateNumber, pendingTotal,
                        Math.Round(collectionAge, 1)));
            }
            if (stock.Count == 0 && pendingTotal == 0)
                alerts.Add(new DistributionAlert(
                    "TripNotClosed", "سفر تسویه‌شده‌ی بسته‌نشده",
                    "Warning", "هشدار",
                    $"سفر {trip.TripNumber} آماده‌ی بستن است",
                    $"سفر {trip.TripNumber} راننده {trip.Driver!.FullName} تکمیل شده و مانده‌ای ندارد ولی هنوز بسته نشده است؛ کیلومتر و سوخت را ثبت و سفر را ببندید.",
                    trip.Id, trip.TripNumber, trip.Driver.FullName,
                    trip.Vehicle.PlateNumber, null, Math.Round(age, 1)));
        }
        return alerts
            .OrderBy(a => a.Severity == "Critical" ? 0 : 1)
            .ThenByDescending(a => a.AgeHours).ToList();
    }
}
