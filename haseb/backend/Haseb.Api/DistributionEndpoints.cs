using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api;

// endpointهای سفر توزیع و وصول راننده (فاز B توزیع؛ سند طراحی
// docs/design/distribution-fleet-fa.md بخش‌های ۴ تا ۷). دو سطح دسترسی
// جدا است: برنامه‌ریزی/مدیریت سفر (distribution.trips.*) و «سفرهای
// من» راننده (distribution.my-trips.*) که علاوه بر دسترسی، مالکیت
// سفر هم سمت سرور بررسی می‌شود و سفر راننده‌ی دیگر 404 می‌گیرد.
// خطاها فارسی و کد وضعیت معنادار است: 400 اعتبارسنجی، 403 دسترسی،
// 404 نبودن/مالکیت، 409 تعارض وضعیت/ظرفیت.

public record TripInput(
    DateOnly? TripDate = null, int VehicleId = 0, int DriverId = 0,
    int? RouteId = null, string? Notes = null,
    List<int>? OrderIds = null, bool AllowOverCapacity = false,
    string? IdempotencyKey = null);

public record AssignOrdersInput(
    List<int>? OrderIds = null, bool AllowOverCapacity = false);

public record TripTransitionInput(
    string? TargetStatus = null, string? Reason = null);

public record TripLineInput(int OrderLineId, decimal Quantity);

public record LoadStopInput(
    List<TripLineInput>? Lines = null, bool AllowOverCapacity = false,
    string? Notes = null, string? IdempotencyKey = null);

public record DeliverStopInput(
    List<TripLineInput>? Lines = null, string? ReceiverName = null,
    string? Notes = null, string? IdempotencyKey = null);

public record FailStopInput(string? Reason = null);

public record ReturnStopInput(
    List<TripLineInput>? Lines = null, string? Reason = null,
    string? Notes = null, string? IdempotencyKey = null);

public record CollectStopInput(
    decimal Amount = 0, string? Method = null,
    List<PaymentAllocationInput>? Allocations = null,
    ChequeDetailsInput2? Cheque = null, string? Reference = null,
    string? Notes = null, string? IdempotencyKey = null);

public record PaymentAllocationInput(int InvoiceId, decimal Amount);

public record ChequeDetailsInput2(
    string? ChequeNumber = null, string? BankName = null,
    DateOnly? DueDate = null);

public record ReorderStopsInput(List<int>? StopIds = null);

// ورودی‌های بستن سفر و تسویه (فاز C).
public record StockDispositionLineInput(
    int ProductId, int StockBatchId, decimal Quantity,
    string? Destination = null);

public record StockDispositionInput(
    List<StockDispositionLineInput>? Lines = null, string? Reason = null,
    string? IdempotencyKey = null);

public record HandoverInput(
    int? TreasuryAccountId = null, decimal? ActualAmount = null,
    string? VarianceReason = null, string? Notes = null,
    string? IdempotencyKey = null);

public record CloseTripInput(
    decimal? DistanceKm = null, decimal? FuelAmount = null,
    int? FuelTreasuryAccountId = null, string? Notes = null,
    string? IdempotencyKey = null);

public static class DistributionEndpoints
{
    private static ActorContext? Actor(HttpContext context) =>
        ActorContext.FromPrincipal(context.User,
            context.Connection.RemoteIpAddress?.ToString(),
            context.TraceIdentifier);

    private static TripActor ManagerActor(HttpContext context)
    {
        var actor = Actor(context);
        return new TripActor(actor?.UserId ?? 0, ScopeAll: true,
            actor?.HasPermission(
                "distribution.trips.override-capacity") ?? false);
    }

    private static TripActor DriverActor(HttpContext context) =>
        new(Actor(context)?.UserId ?? 0, ScopeAll: false,
            CanOverrideCapacity: false);

    private static string? IdempotencyKey(
        HttpRequest request, string? bodyKey) =>
        request.Headers["Idempotency-Key"].FirstOrDefault() ?? bodyKey;

    private static List<FulfillmentLineRequest>? Lines(
        List<TripLineInput>? lines) =>
        lines?.Select(l => new FulfillmentLineRequest(
            l.OrderLineId, l.Quantity)).ToList();

    private static IResult TripError(TripResult result) =>
        result.Status switch
        {
            TripResultStatus.NotFound =>
                Results.NotFound(new { error = result.Error }),
            TripResultStatus.Conflict =>
                Results.Conflict(new { error = result.Error }),
            TripResultStatus.Forbidden => Results.Json(
                new { error = result.Error },
                statusCode: StatusCodes.Status403Forbidden),
            _ => Results.BadRequest(new { error = result.Error })
        };

    private static object CapacityBody(CapacitySummary capacity) => new
    {
        weightKg = capacity.WeightKg,
        volumeM3 = capacity.VolumeM3,
        capacityWeightKg = capacity.CapacityWeightKg,
        capacityVolumeM3 = capacity.CapacityVolumeM3,
        unknownWeightLines = capacity.UnknownWeightLines,
        unknownVolumeLines = capacity.UnknownVolumeLines,
        overWeight = capacity.OverWeight,
        overVolume = capacity.OverVolume,
        coldChainViolation = capacity.ColdChainViolation,
        warnings = capacity.Warnings
    };

    private static object StopBody(TripStop stop) => new
    {
        id = stop.Id,
        sequence = stop.Sequence,
        status = stop.Status,
        statusLabel = TripStopStatuses.Label(stop.Status),
        salesOrderId = stop.SalesOrderId,
        orderNumber = stop.SalesOrder?.OrderNumber,
        orderStatus = stop.SalesOrder?.Status,
        orderStatusLabel = stop.SalesOrder is null
            ? null : SalesOrderStatuses.Label(stop.SalesOrder.Status),
        orderGrandTotal = stop.SalesOrder?.GrandTotal,
        customerId = stop.CustomerId,
        customerName = stop.Customer?.Name,
        customerCode = stop.Customer?.Code,
        customerPhone = stop.Customer?.Phone,
        customerCity = stop.Customer?.City,
        customerAddress = stop.Customer?.Address,
        failureReason = stop.FailureReason,
        receiverName = stop.ReceiverName,
        deliveryNotes = stop.DeliveryNotes,
        notes = stop.Notes,
        firstLoadedAt = stop.FirstLoadedAt,
        deliveredAt = stop.DeliveredAt,
        failedAt = stop.FailedAt,
        lines = (stop.SalesOrder?.Lines ?? new List<SalesOrderLine>())
            .Select(line => new
            {
                orderLineId = line.Id,
                productId = line.ProductId,
                productName = line.Product?.Name,
                unit = line.Product?.Unit,
                baseQuantity = line.BaseQuantity,
                loadedQuantity = line.LoadedQuantity,
                deliveredQuantity = line.DeliveredQuantity,
                returnedQuantity = line.ReturnedQuantity,
                remainingToLoad = line.BaseQuantity - line.LoadedQuantity
                    - line.RemainingCancelledQuantity,
                loadedUndelivered = line.LoadedQuantity
                    - line.DeliveredQuantity,
                unitPrice = line.UnitPrice,
                lineTotal = line.LineTotal
            }).ToList()
    };

    private static object TripSummaryBody(DistributionTrip trip) => new
    {
        id = trip.Id,
        tripNumber = trip.TripNumber,
        tripDate = trip.TripDate,
        status = trip.Status,
        statusLabel = TripStatuses.Label(trip.Status),
        allowedTransitions = TripStatuses.AllowedTransitions(trip.Status),
        vehicleId = trip.VehicleId,
        vehiclePlate = trip.Vehicle?.PlateNumber,
        vehicleType = trip.Vehicle?.Type,
        vehicleTypeLabel = trip.Vehicle is null
            ? null : VehicleTypes.Label(trip.Vehicle.Type),
        isRefrigerated = trip.Vehicle?.IsRefrigerated,
        capacityWeightKg = trip.Vehicle?.CapacityWeightKg,
        capacityVolumeM3 = trip.Vehicle?.CapacityVolumeM3,
        warehouseId = trip.Vehicle?.WarehouseId,
        driverId = trip.DriverId,
        driverName = trip.Driver?.FullName,
        driverPhone = trip.Driver?.Phone,
        routeId = trip.RouteId,
        routeName = trip.Route?.Name,
        routeCode = trip.Route?.Code,
        notes = trip.Notes,
        departedAt = trip.DepartedAt,
        completedAt = trip.CompletedAt,
        closedAt = trip.ClosedAt,
        distanceKm = trip.DistanceKm,
        cancelledAt = trip.CancelledAt,
        cancelReason = trip.CancelReason,
        stopCount = trip.Stops.Count(s =>
            s.Status != TripStopStatuses.Cancelled),
        deliveredStopCount = trip.Stops.Count(s =>
            s.Status is TripStopStatuses.Delivered
                or TripStopStatuses.PartiallyDelivered),
        failedStopCount = trip.Stops.Count(s =>
            s.Status == TripStopStatuses.Failed),
        capacity = trip.Vehicle is null
            ? null : CapacityBody(TripService.TripCapacity(trip)),
        createdAt = trip.CreatedAt,
        updatedAt = trip.UpdatedAt
    };

    private static object CollectionBody(DriverCollection collection) => new
    {
        id = collection.Id,
        collectionNumber = collection.CollectionNumber,
        tripId = collection.DistributionTripId,
        tripNumber = collection.DistributionTrip?.TripNumber,
        tripStopId = collection.TripStopId,
        driverId = collection.DriverId,
        driverName = collection.Driver?.FullName,
        customerId = collection.CustomerId,
        customerName = collection.Customer?.Name,
        customerPaymentId = collection.CustomerPaymentId,
        paymentNumber = collection.CustomerPayment?.PaymentNumber,
        paymentReversed = collection.CustomerPayment?.IsReversed ?? false,
        amount = collection.Amount,
        method = collection.Method,
        methodLabel = PaymentMethods.Label(collection.Method),
        // وضعیت نمایشی: برگشت دریافت، وصول را هم برگشت‌خورده نشان می‌دهد.
        status = collection.CustomerPayment?.IsReversed == true
            ? DriverCollectionStatuses.Reversed : collection.Status,
        statusLabel = DriverCollectionStatuses.Label(
            collection.CustomerPayment?.IsReversed == true
                ? DriverCollectionStatuses.Reversed : collection.Status),
        collectedAt = collection.CollectedAt,
        handedOverAt = collection.HandedOverAt,
        notes = collection.Notes
    };

    private static object BalanceBody(DriverBalanceInfo balance) => new
    {
        driverId = balance.DriverId,
        driverName = balance.DriverName,
        cashPending = balance.CashPending,
        cardPending = balance.CardPending,
        chequePending = balance.ChequePending,
        totalPending = balance.TotalPending,
        pendingCount = balance.PendingCount,
        oldestCollectedAt = balance.OldestCollectedAt
    };

    private static async Task<object> TripDetailBodyAsync(
        HasebDbContext db, DistributionTrip trip, CancellationToken ct)
    {
        var collections = await TripService.TripCollectionsAsync(
            db, trip.Id, ct);
        var vehicleStock = trip.Vehicle is null
            ? new List<(Product, decimal)>()
            : await TripService.VehicleStockAsync(
                db, trip.Vehicle.WarehouseId, ct);
        var orderIds = trip.Stops.Select(s => s.SalesOrderId).ToList();
        var invoices = await db.SalesInvoices.AsNoTracking()
            .Where(i => orderIds.Contains(i.SalesOrderId))
            .OrderBy(i => i.IssuedAt).ThenBy(i => i.Id).ToListAsync(ct);
        var paid = await FulfillmentService.InvoicePaidAmountsAsync(
            db, invoices.Select(i => i.Id).ToList(), ct);
        var vehicleReturns = await db.SalesReturns.AsNoTracking()
            .Include(r => r.Lines).ThenInclude(l => l.Product)
            .Where(r => r.DistributionTripId == trip.Id)
            .OrderBy(r => r.Id).ToListAsync(ct);
        return new
        {
            trip = TripSummaryBody(trip),
            stops = trip.Stops
                .Where(s => s.Status != TripStopStatuses.Cancelled)
                .OrderBy(s => s.Sequence).ThenBy(s => s.Id)
                .Select(StopBody).ToList(),
            collections = collections.Select(CollectionBody).ToList(),
            pendingCollectionTotal = collections
                .Where(c => c.Status
                        == DriverCollectionStatuses.PendingHandover
                    && c.CustomerPayment?.IsReversed != true)
                .Sum(c => c.Amount),
            vehicleStock = vehicleStock.Select(item => new
            {
                productId = item.Item1.Id,
                productName = item.Item1.Name,
                unit = item.Item1.Unit,
                quantity = item.Item2
            }).ToList(),
            invoices = invoices.Select(invoice => new
            {
                id = invoice.Id,
                invoiceNumber = invoice.InvoiceNumber,
                salesOrderId = invoice.SalesOrderId,
                customerId = invoice.CustomerId,
                grandTotal = invoice.GrandTotal,
                amountPaid = paid[invoice.Id],
                amountRemaining = invoice.GrandTotal - paid[invoice.Id],
                dueDate = invoice.DueDate
            }).ToList(),
            returns = vehicleReturns.Select(r => new
            {
                id = r.Id,
                returnNumber = r.ReturnNumber,
                salesOrderId = r.SalesOrderId,
                tripStopId = r.TripStopId,
                status = r.Status,
                statusLabel = SalesReturnStatuses.Label(r.Status),
                reason = r.Reason,
                lines = r.Lines.Select(l => new
                {
                    productId = l.ProductId,
                    productName = l.Product?.Name,
                    quantity = l.Quantity
                }).ToList()
            }).ToList()
        };
    }

    private static async Task<IResult> TripResultResponseAsync(
        HasebDbContext db, TripResult result, HttpContext context,
        string? auditAction, string? auditReason = null,
        CancellationToken ct = default)
    {
        if (result.Status is TripResultStatus.NotFound
            or TripResultStatus.BadRequest or TripResultStatus.Conflict
            or TripResultStatus.Forbidden)
            return TripError(result);
        if (auditAction is not null
            && result.Status is TripResultStatus.Created
                or TripResultStatus.Ok)
            await AuditService.AppendAsync(db, Actor(context), auditAction,
                "DistributionTrip", result.Trip?.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    tripNumber = result.Trip?.TripNumber,
                    status = result.Trip?.Status,
                    vehicleId = result.Trip?.VehicleId,
                    driverId = result.Trip?.DriverId,
                    capacityOverrideUsed = result.CapacityOverrideUsed,
                    loadingNumber = result.Loading?.LoadingNumber,
                    deliveryNumber = result.Delivery?.DeliveryNumber,
                    invoiceNumber = result.Invoice?.InvoiceNumber,
                    returnNumber = result.Return?.ReturnNumber,
                    collectionNumber = result.Collection?.CollectionNumber,
                    amount = result.Collection?.Amount,
                    warnings = result.Warnings
                }),
                reason: auditReason, ct: ct);
        var body = new Dictionary<string, object?>
        {
            ["warnings"] = result.Warnings ?? Array.Empty<string>(),
            ["capacityOverrideUsed"] = result.CapacityOverrideUsed
        };
        if (result.Trip is not null)
            body["detail"] = await TripDetailBodyAsync(db, result.Trip, ct);
        if (result.Stop is not null)
            body["stop"] = StopBody(result.Stop);
        if (result.Loading is not null)
            body["loading"] = new
            {
                id = result.Loading.Id,
                loadingNumber = result.Loading.LoadingNumber,
                salesOrderId = result.Loading.SalesOrderId,
                transitWarehouseId = result.Loading.TransitWarehouseId,
                lines = result.Loading.Lines.Select(l => new
                {
                    orderLineId = l.SalesOrderLineId,
                    productId = l.ProductId,
                    quantity = l.Quantity
                }).ToList()
            };
        if (result.Delivery is not null)
            body["delivery"] = new
            {
                id = result.Delivery.Id,
                deliveryNumber = result.Delivery.DeliveryNumber,
                receiverName = result.Delivery.ReceiverName,
                lines = result.Delivery.Lines.Select(l => new
                {
                    orderLineId = l.SalesOrderLineId,
                    productId = l.ProductId,
                    quantity = l.Quantity
                }).ToList()
            };
        if (result.Invoice is not null)
        {
            var summary = await FulfillmentService.SummarizeInvoiceAsync(
                db, result.Invoice, ct);
            body["invoice"] = new
            {
                id = result.Invoice.Id,
                invoiceNumber = result.Invoice.InvoiceNumber,
                grandTotal = result.Invoice.GrandTotal,
                amountPaid = summary.AmountPaid,
                amountRemaining = summary.AmountRemaining,
                status = summary.Status,
                statusLabel = summary.StatusLabel,
                dueDate = result.Invoice.DueDate
            };
        }
        if (result.Return is not null)
            body["return"] = new
            {
                id = result.Return.Id,
                returnNumber = result.Return.ReturnNumber,
                status = result.Return.Status,
                statusLabel = SalesReturnStatuses.Label(result.Return.Status)
            };
        if (result.Collection is not null)
            body["collection"] = CollectionBody(result.Collection);
        if (result.Payment is not null)
            body["payment"] = new
            {
                id = result.Payment.Id,
                paymentNumber = result.Payment.PaymentNumber,
                amount = result.Payment.Amount,
                method = result.Payment.Method,
                isPendingTreasuryHandover =
                    result.Payment.IsPendingTreasuryHandover
            };
        return result.Status == TripResultStatus.Created
            ? Results.Created(
                $"/api/v1/distribution/trips/{result.Trip?.Id}", body)
            : Results.Ok(body);
    }


    // ---- بستن سفر و تسویه (فاز C) ----

    private static object DispositionBody(TripStockDisposition d) => new
    {
        id = d.Id,
        documentNumber = d.DocumentNumber,
        type = d.Type,
        typeLabel = TripStockDispositionTypes.Label(d.Type),
        reason = d.Reason,
        approvedByUserId = d.ApprovedByUserId,
        createdAt = d.CreatedAt,
        lines = d.Lines.Select(l => new
        {
            productId = l.ProductId,
            productName = l.Product?.Name,
            stockBatchId = l.StockBatchId,
            batchCode = l.StockBatch?.BatchCode,
            quantity = l.Quantity,
            destination = l.Destination,
            destinationLabel = TripStockDestinations.Label(l.Destination)
        }).ToList()
    };

    private static object HandoverBody(DriverHandover h) => new
    {
        id = h.Id,
        handoverNumber = h.HandoverNumber,
        tripId = h.DistributionTripId,
        driverId = h.DriverId,
        treasuryAccountId = h.TreasuryAccountId,
        treasuryAccountName = h.TreasuryAccount?.Name,
        expectedCashCard = h.ExpectedCashCardAmount,
        actualAmount = h.ActualAmount,
        varianceAmount = h.VarianceAmount,
        varianceReason = h.VarianceReason,
        chequeAmount = h.ChequeAmount,
        createdAt = h.CreatedAt,
        lines = h.Lines.Select(l => new
        {
            driverCollectionId = l.DriverCollectionId,
            amount = l.Amount,
            method = l.Method,
            methodLabel = PaymentMethods.Label(l.Method)
        }).ToList()
    };

    private static object SummaryBody(TripClosingSummary summary) => new
    {
        orders = summary.Orders,
        deliveredStops = summary.DeliveredStops,
        partialStops = summary.PartialStops,
        failedStops = summary.FailedStops,
        returnsCount = summary.ReturnsCount,
        collectedCash = summary.CollectedCash,
        collectedCard = summary.CollectedCard,
        collectedCheque = summary.CollectedCheque,
        collectedTotal = summary.CollectedTotal,
        shortageQuantity = summary.ShortageQuantity,
        distanceKm = summary.DistanceKm,
        fuelAmount = summary.FuelAmount
    };

    private static object ChecklistBody(TripClosingChecklist checklist)
    {
        var trip = checklist.Trip;
        var summary = checklist.Summary;
        return new
        {
            trip = new
            {
                id = trip.Id,
                tripNumber = trip.TripNumber,
                status = trip.Status,
                statusLabel = TripStatuses.Label(trip.Status),
                tripDate = trip.TripDate,
                vehicleId = trip.VehicleId,
                vehiclePlate = trip.Vehicle?.PlateNumber,
                driverId = trip.DriverId,
                driverName = trip.Driver?.FullName,
                completedAt = trip.CompletedAt,
                closedAt = trip.ClosedAt,
                distanceKm = trip.DistanceKm,
                fuelAmount = summary.FuelAmount
            },
            checklist = new
            {
                stopsTotal = summary.Orders,
                deliveredStops = summary.DeliveredStops,
                partialStops = summary.PartialStops,
                failedStops = summary.FailedStops,
                vehicleStock = checklist.VehicleStock.Select(line => new
                {
                    productId = line.ProductId,
                    productName = line.ProductName,
                    unit = line.Unit,
                    stockBatchId = line.StockBatchId,
                    batchCode = line.BatchCode,
                    expiryDate = line.ExpiryDate,
                    isExpired = line.IsExpired,
                    quantity = line.Quantity
                }).ToList(),
                pendingCollections = checklist.PendingCollections
                    .Select(CollectionBody).ToList(),
                pendingCash = checklist.PendingCash,
                pendingCard = checklist.PendingCard,
                pendingCheque = checklist.PendingCheque,
                pendingTotal = checklist.PendingTotal,
                blockers = checklist.Blockers,
                canClose = checklist.CanClose
            },
            dispositions = checklist.Dispositions
                .Select(DispositionBody).ToList(),
            handovers = checklist.Handovers.Select(HandoverBody).ToList(),
            summary = SummaryBody(summary)
        };
    }

    private static async Task<IResult> ClosingResponseAsync(
        HasebDbContext db, ClosingResult result, HttpContext context,
        string? auditAction, string? auditReason = null)
    {
        if (result.Status is TripResultStatus.NotFound
            or TripResultStatus.BadRequest or TripResultStatus.Forbidden)
            return TripError(new TripResult(result.Status,
                Error: result.Error));
        if (result.Status == TripResultStatus.Conflict)
        {
            var conflictBody = new Dictionary<string, object?>
            {
                ["error"] = result.Error
            };
            if (result.Checklist is not null)
                conflictBody["closing"] = ChecklistBody(result.Checklist);
            return Results.Conflict(conflictBody);
        }
        if (auditAction is not null
            && result.Status is TripResultStatus.Created
                or TripResultStatus.Ok)
            await AuditService.AppendAsync(db, Actor(context), auditAction,
                "DistributionTrip", result.Trip?.Id.ToString(),
                afterJson: AuditService.Json(new
                {
                    tripNumber = result.Trip?.TripNumber,
                    status = result.Trip?.Status,
                    dispositionNumber = result.Disposition?.DocumentNumber,
                    dispositionType = result.Disposition?.Type,
                    handoverNumber = result.Handover?.HandoverNumber,
                    expectedCashCard =
                        result.Handover?.ExpectedCashCardAmount,
                    actualAmount = result.Handover?.ActualAmount,
                    varianceAmount = result.Handover?.VarianceAmount,
                    chequeAmount = result.Handover?.ChequeAmount,
                    distanceKm = result.Trip?.DistanceKm
                }),
                reason: auditReason, ct: context.RequestAborted);
        var body = new Dictionary<string, object?>
        {
            ["warnings"] = result.Warnings ?? Array.Empty<string>()
        };
        if (result.Checklist is not null)
            body["closing"] = ChecklistBody(result.Checklist);
        if (result.Disposition is not null)
            body["disposition"] = DispositionBody(result.Disposition);
        if (result.Handover is not null)
            body["handover"] = HandoverBody(result.Handover);
        if (result.Trip is not null)
            body["trip"] = TripSummaryBody(result.Trip);
        if (result.Checklist is not null)
            body["summary"] = SummaryBody(result.Checklist.Summary);
        return result.Status == TripResultStatus.Created
            ? Results.Created(
                $"/api/v1/distribution/trips/{result.Trip?.Id}/closing",
                body)
            : Results.Ok(body);
    }

    public static void MapDistributionEndpoints(
        this WebApplication app, DistributionSettings settings,
        ClosingSettings closingSettings)
    {
        // ---- برنامه‌ریزی و مدیریت سفر ----
        app.MapGet("/api/v1/distribution/trips", async (
            string? status, DateOnly? date, int? driverId, int? vehicleId,
            int? page, int? pageSize,
            HasebDbContext db, HttpContext context) =>
        {
            var trips = await TripService.ListTripsAsync(db,
                ManagerActor(context), status, date, driverId, vehicleId);
            var (pg, ps) = Pagination.Normalize(page, pageSize);
            var pageTrips = Pagination.Requested(page, pageSize)
                ? Pagination.Slice(trips, pg, ps) : trips;
            return Results.Ok(new
            {
                items = pageTrips.Select(TripSummaryBody).ToList(),
                total = trips.Count, page = pg, pageSize = ps
            });
        }).RequirePermission("distribution.trips.view");

        app.MapGet("/api/v1/distribution/trips/{id:int}", async (
            int id, HasebDbContext db, HttpContext context) =>
        {
            var result = await TripService.GetTripAsync(
                db, id, ManagerActor(context));
            return result.Trip is null
                ? TripError(result)
                : Results.Ok(await TripDetailBodyAsync(db, result.Trip,
                    context.RequestAborted));
        }).RequirePermission("distribution.trips.view");

        app.MapPost("/api/v1/distribution/trips", async (
            TripInput input, HttpRequest request, HasebDbContext db,
            HttpContext context) =>
        {
            var result = await TripService.CreateTripAsync(db, settings,
                new CreateTripRequest(input.TripDate, input.VehicleId,
                    input.DriverId, input.RouteId, input.Notes,
                    input.OrderIds, input.AllowOverCapacity,
                    IdempotencyKey(request, input.IdempotencyKey)),
                ManagerActor(context));
            return await TripResultResponseAsync(db, result, context,
                "distribution.trips.create");
        }).RequirePermission("distribution.trips.manage");

        app.MapPut("/api/v1/distribution/trips/{id:int}", async (
            int id, TripInput input, HasebDbContext db,
            HttpContext context) =>
        {
            var result = await TripService.UpdateTripAsync(db, settings, id,
                new UpdateTripRequest(input.TripDate, input.VehicleId,
                    input.DriverId, input.RouteId, input.Notes,
                    input.AllowOverCapacity),
                ManagerActor(context));
            return await TripResultResponseAsync(db, result, context,
                "distribution.trips.update");
        }).RequirePermission("distribution.trips.manage");

        app.MapPost("/api/v1/distribution/trips/{id:int}/orders", async (
            int id, AssignOrdersInput input, HasebDbContext db,
            HttpContext context) =>
        {
            var result = await TripService.AssignOrdersAsync(db, settings,
                id, new AssignOrdersRequest(input.OrderIds,
                    input.AllowOverCapacity), ManagerActor(context));
            return await TripResultResponseAsync(db, result, context,
                "distribution.trips.assign-orders");
        }).RequirePermission("distribution.trips.manage");

        app.MapDelete(
            "/api/v1/distribution/trips/{id:int}/stops/{stopId:int}",
            async (int id, int stopId, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.RemoveStopAsync(
                    db, id, stopId, ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.remove-stop");
            }).RequirePermission("distribution.trips.manage");

        app.MapPut("/api/v1/distribution/trips/{id:int}/stops/order",
            async (int id, ReorderStopsInput input, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.ReorderStopsAsync(db, id,
                    input.StopIds ?? new List<int>(),
                    ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.reorder-stops");
            }).RequirePermission("distribution.trips.manage");

        app.MapPost("/api/v1/distribution/trips/{id:int}/transition",
            async (int id, TripTransitionInput input, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.TransitionAsync(db, id,
                    new TripTransitionRequest(input.TargetStatus,
                        input.Reason), ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.transition", input.Reason);
            }).RequirePermission("distribution.trips.manage");

        app.MapPost(
            "/api/v1/distribution/trips/{id:int}/stops/{stopId:int}/load",
            async (int id, int stopId, LoadStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.LoadStopAsync(db, settings,
                    id, stopId,
                    new LoadStopRequest(Lines(input.Lines),
                        input.AllowOverCapacity, input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.load");
            }).RequirePermission("distribution.trips.load");

        app.MapPost(
            "/api/v1/distribution/trips/{id:int}/stops/{stopId:int}/deliver",
            async (int id, int stopId, DeliverStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.DeliverStopAsync(db, id,
                    stopId,
                    new DeliverStopRequest(Lines(input.Lines),
                        input.ReceiverName, input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.deliver");
            }).RequirePermission("distribution.trips.manage");

        app.MapPost(
            "/api/v1/distribution/trips/{id:int}/stops/{stopId:int}/fail",
            async (int id, int stopId, FailStopInput input,
                HasebDbContext db, HttpContext context) =>
            {
                var result = await TripService.FailStopAsync(db, id, stopId,
                    new FailStopRequest(input.Reason),
                    ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.fail-stop", input.Reason);
            }).RequirePermission("distribution.trips.manage");

        app.MapPost(
            "/api/v1/distribution/trips/{id:int}/stops/{stopId:int}/return",
            async (int id, int stopId, ReturnStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.ReturnAtStopAsync(db, id,
                    stopId,
                    new ReturnStopRequest(Lines(input.Lines), input.Reason,
                        input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.return", input.Reason);
            }).RequirePermission("distribution.trips.manage");

        app.MapPost(
            "/api/v1/distribution/trips/{id:int}/stops/{stopId:int}/collect",
            async (int id, int stopId, CollectStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.CollectAtStopAsync(db, id,
                    stopId, CollectRequest(input, request),
                    ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.trips.collect");
            }).RequirePermission("distribution.trips.manage");

        app.MapGet("/api/v1/distribution/assignable-orders", async (
            int? routeId, HasebDbContext db) =>
        {
            var orders = await TripService.AssignableOrdersAsync(db, routeId);
            return Results.Ok(new
            {
                items = orders.Select(info => new
                {
                    orderId = info.Order.Id,
                    orderNumber = info.Order.OrderNumber,
                    status = info.Order.Status,
                    statusLabel = SalesOrderStatuses.Label(info.Order.Status),
                    customerId = info.Order.CustomerId,
                    customerName = info.Order.Customer?.Name,
                    customerCity = info.Order.Customer?.City,
                    routeId = info.Order.Customer?.RouteId,
                    routeSequence = info.Order.Customer?.RouteSequence,
                    grandTotal = info.Order.GrandTotal,
                    weightKg = info.WeightKg,
                    volumeM3 = info.VolumeM3,
                    unknownWeightLines = info.UnknownWeightLines,
                    unknownVolumeLines = info.UnknownVolumeLines,
                    requiresRefrigeration = info.RequiresRefrigeration,
                    lineCount = info.Order.Lines.Count
                }).ToList(),
                total = orders.Count
            });
        }).RequirePermission("distribution.trips.view");

        // ---- مرجوعی روی خودرو و دریافت انبار ----
        app.MapGet("/api/v1/distribution/vehicle-returns", async (
            HasebDbContext db) =>
        {
            var returns = await TripService.VehicleReturnsAsync(db);
            return Results.Ok(new
            {
                items = returns.Select(r => new
                {
                    id = r.Id,
                    returnNumber = r.ReturnNumber,
                    customerId = r.CustomerId,
                    customerName = r.Customer?.Name,
                    salesOrderId = r.SalesOrderId,
                    orderNumber = r.SalesOrder?.OrderNumber,
                    tripId = r.DistributionTripId,
                    tripNumber = r.DistributionTrip?.TripNumber,
                    vehicleWarehouseId = r.VehicleWarehouseId,
                    vehicleWarehouseName = r.VehicleWarehouse?.Name,
                    status = r.Status,
                    statusLabel = SalesReturnStatuses.Label(r.Status),
                    reason = r.Reason,
                    createdAt = r.CreatedAt,
                    lines = r.Lines.Select(l => new
                    {
                        productId = l.ProductId,
                        productName = l.Product?.Name,
                        quantity = l.Quantity
                    }).ToList()
                }).ToList(),
                total = returns.Count
            });
        }).RequirePermission("distribution.trips.view");

        app.MapPost(
            "/api/v1/distribution/vehicle-returns/{id:int}/receive",
            async (int id, HasebDbContext db, HttpContext context) =>
            {
                var result = await TripService.ReceiveVehicleReturnAsync(
                    db, id, ManagerActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.vehicle-returns.receive");
            }).RequirePermission("quarantine.return");

        // ---- مانده‌ی وصول راننده‌ها (مدیر توزیع/مالی) ----
        app.MapGet("/api/v1/distribution/driver-balances", async (
            HasebDbContext db) =>
        {
            var balances = await TripService.DriverBalancesAsync(db);
            return Results.Ok(new
            {
                items = balances.Select(BalanceBody).ToList(),
                totalPending = balances.Sum(b => b.TotalPending)
            });
        }).RequirePermission("distribution.collections.view");

        app.MapGet(
            "/api/v1/distribution/drivers/{driverId:int}/balance",
            async (int driverId, HasebDbContext db) =>
            {
                var driver = await db.Drivers.AsNoTracking()
                    .SingleOrDefaultAsync(d => d.Id == driverId);
                if (driver is null)
                    return Results.NotFound(
                        new { error = "راننده پیدا نشد." });
                var balances = await TripService.DriverBalancesAsync(
                    db, driverId);
                var collections = await TripService.DriverCollectionsAsync(
                    db, driverId);
                return Results.Ok(new
                {
                    balance = balances.Count > 0
                        ? BalanceBody(balances[0]) : null,
                    collections = collections.Select(CollectionBody).ToList()
                });
            }).RequirePermission("distribution.collections.view");

        // ---- سفرهای من (راننده؛ مالکیت سمت سرور) ----
        app.MapGet("/api/v1/distribution/my-trips", async (
            string? status, HasebDbContext db, HttpContext context) =>
        {
            var actor = DriverActor(context);
            var driver = await TripService.DriverOfUserAsync(
                db, actor.UserId);
            if (driver is null)
                return Results.Json(new
                {
                    error = "حساب کاربری شما به هیچ راننده‌ای وصل نیست؛ برای مشاهده‌ی سفرها با مدیر توزیع هماهنگ کنید."
                }, statusCode: StatusCodes.Status403Forbidden);
            var trips = await TripService.ListTripsAsync(
                db, actor, status);
            var balances = await TripService.DriverBalancesAsync(
                db, driver.Id);
            return Results.Ok(new
            {
                driver = new
                {
                    id = driver.Id,
                    fullName = driver.FullName,
                    phone = driver.Phone
                },
                balance = balances.Count > 0
                    ? BalanceBody(balances[0]) : null,
                items = trips.Select(TripSummaryBody).ToList(),
                total = trips.Count
            });
        }).RequirePermission("distribution.my-trips.view");

        app.MapGet("/api/v1/distribution/my-trips/{id:int}", async (
            int id, HasebDbContext db, HttpContext context) =>
        {
            var result = await TripService.GetTripAsync(
                db, id, DriverActor(context));
            return result.Trip is null
                ? TripError(result)
                : Results.Ok(await TripDetailBodyAsync(db, result.Trip,
                    context.RequestAborted));
        }).RequirePermission("distribution.my-trips.view");

        app.MapGet("/api/v1/distribution/my-balance", async (
            HasebDbContext db, HttpContext context) =>
        {
            var actor = DriverActor(context);
            var driver = await TripService.DriverOfUserAsync(
                db, actor.UserId);
            if (driver is null)
                return Results.Json(new
                {
                    error = "حساب کاربری شما به هیچ راننده‌ای وصل نیست."
                }, statusCode: StatusCodes.Status403Forbidden);
            var balances = await TripService.DriverBalancesAsync(
                db, driver.Id);
            var collections = await TripService.DriverCollectionsAsync(
                db, driver.Id);
            return Results.Ok(new
            {
                driver = new { id = driver.Id, fullName = driver.FullName },
                balance = balances.Count > 0
                    ? BalanceBody(balances[0]) : null,
                collections = collections.Select(CollectionBody).ToList()
            });
        }).RequirePermission("distribution.my-trips.view");

        app.MapPost("/api/v1/distribution/my-trips/{id:int}/transition",
            async (int id, TripTransitionInput input, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.TransitionAsync(db, id,
                    new TripTransitionRequest(input.TargetStatus,
                        input.Reason), DriverActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.my-trips.transition", input.Reason);
            }).RequirePermission("distribution.my-trips.deliver");

        app.MapPost(
            "/api/v1/distribution/my-trips/{id:int}/stops/{stopId:int}/deliver",
            async (int id, int stopId, DeliverStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.DeliverStopAsync(db, id,
                    stopId,
                    new DeliverStopRequest(Lines(input.Lines),
                        input.ReceiverName, input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    DriverActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.my-trips.deliver");
            }).RequirePermission("distribution.my-trips.deliver");

        app.MapPost(
            "/api/v1/distribution/my-trips/{id:int}/stops/{stopId:int}/fail",
            async (int id, int stopId, FailStopInput input,
                HasebDbContext db, HttpContext context) =>
            {
                var result = await TripService.FailStopAsync(db, id, stopId,
                    new FailStopRequest(input.Reason), DriverActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.my-trips.fail-stop", input.Reason);
            }).RequirePermission("distribution.my-trips.deliver");

        app.MapPost(
            "/api/v1/distribution/my-trips/{id:int}/stops/{stopId:int}/return",
            async (int id, int stopId, ReturnStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.ReturnAtStopAsync(db, id,
                    stopId,
                    new ReturnStopRequest(Lines(input.Lines), input.Reason,
                        input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    DriverActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.my-trips.return", input.Reason);
            }).RequirePermission("distribution.my-trips.deliver");

        app.MapPost(
            "/api/v1/distribution/my-trips/{id:int}/stops/{stopId:int}/collect",
            async (int id, int stopId, CollectStopInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripService.CollectAtStopAsync(db, id,
                    stopId, CollectRequest(input, request),
                    DriverActor(context));
                return await TripResultResponseAsync(db, result, context,
                    "distribution.my-trips.collect");
            }).RequirePermission("distribution.my-trips.collect");

        // ---- بستن سفر و تسویه (فاز C) ----
        app.MapGet("/api/v1/distribution/trips/{id:int}/closing", async (
            int id, HasebDbContext db, HttpContext context) =>
        {
            var result = await TripClosingService.ChecklistAsync(
                db, id, context.RequestAborted);
            return result.Checklist is null
                ? TripError(new TripResult(result.Status,
                    Error: result.Error))
                : Results.Ok(ChecklistBody(result.Checklist));
        }).RequirePermission("distribution.trips.view");

        app.MapPost(
            "/api/v1/distribution/trips/{id:int}/vehicle-stock-return",
            async (int id, StockDispositionInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripClosingService
                    .DisposeVehicleStockAsync(db, id,
                        new StockDispositionRequest(
                            input.Lines?.Select(l =>
                                new StockDispositionLineRequest(
                                    l.ProductId, l.StockBatchId, l.Quantity,
                                    l.Destination)).ToList(),
                            input.Reason,
                            IdempotencyKey(request, input.IdempotencyKey)),
                        shortage: false, Actor(context),
                        context.RequestAborted);
                return await ClosingResponseAsync(db, result, context,
                    "distribution.trips.vehicle-stock-return",
                    input.Reason);
            }).RequirePermission("distribution.trips.close");

        app.MapPost("/api/v1/distribution/trips/{id:int}/shortage",
            async (int id, StockDispositionInput input,
                HttpRequest request, HasebDbContext db,
                HttpContext context) =>
            {
                var result = await TripClosingService
                    .DisposeVehicleStockAsync(db, id,
                        new StockDispositionRequest(
                            input.Lines?.Select(l =>
                                new StockDispositionLineRequest(
                                    l.ProductId, l.StockBatchId, l.Quantity,
                                    l.Destination)).ToList(),
                            input.Reason,
                            IdempotencyKey(request, input.IdempotencyKey)),
                        shortage: true, Actor(context),
                        context.RequestAborted);
                return await ClosingResponseAsync(db, result, context,
                    "distribution.trips.shortage", input.Reason);
            }).RequirePermission("distribution.shortages.approve");

        app.MapPost("/api/v1/distribution/trips/{id:int}/handover",
            async (int id, HandoverInput input, HttpRequest request,
                HasebDbContext db, HttpContext context) =>
            {
                var result = await TripClosingService.HandoverAsync(db, id,
                    new HandoverRequest(input.TreasuryAccountId,
                        input.ActualAmount, input.VarianceReason,
                        input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    Actor(context), context.RequestAborted);
                return await ClosingResponseAsync(db, result, context,
                    "distribution.trips.handover", input.VarianceReason);
            }).RequirePermission("distribution.handovers.create");

        app.MapPost("/api/v1/distribution/trips/{id:int}/close",
            async (int id, CloseTripInput input, HttpRequest request,
                HasebDbContext db, HttpContext context) =>
            {
                var result = await TripClosingService.CloseAsync(db, id,
                    new CloseTripRequest(input.DistanceKm, input.FuelAmount,
                        input.FuelTreasuryAccountId, input.Notes,
                        IdempotencyKey(request, input.IdempotencyKey)),
                    Actor(context), context.RequestAborted);
                return await ClosingResponseAsync(db, result, context,
                    "distribution.trips.close", input.Notes);
            }).RequirePermission("distribution.trips.close");

        app.MapGet("/api/v1/distribution/reports/performance", async (
            DateOnly? from, DateOnly? to, HasebDbContext db,
            HttpContext context) =>
        {
            var today = DateOnly.FromDateTime(DateTime.UtcNow);
            var fromDate = from ?? today.AddDays(-29);
            var toDate = to ?? today;
            if (fromDate > toDate)
                return Results.BadRequest(new
                {
                    error = "تاریخ شروع گزارش عملکرد نمی‌تواند بعد از تاریخ پایان باشد."
                });
            var report = await TripClosingService.PerformanceAsync(
                db, fromDate, toDate, context.RequestAborted);
            return Results.Ok(new
            {
                from = report.From,
                to = report.To,
                drivers = report.Drivers.Select(d => new
                {
                    driverId = d.DriverId,
                    driverName = d.DriverName,
                    trips = d.Trips,
                    closedTrips = d.ClosedTrips,
                    stops = d.Stops,
                    deliveredStops = d.DeliveredStops,
                    failedStops = d.FailedStops,
                    successRatePercent = d.SuccessRatePercent,
                    collectedTotal = d.CollectedTotal,
                    shortageQuantity = d.ShortageQuantity,
                    distanceKm = d.DistanceKm,
                    fuelAmount = d.FuelAmount
                }).ToList(),
                vehicles = report.Vehicles.Select(v => new
                {
                    vehicleId = v.VehicleId,
                    plateNumber = v.PlateNumber,
                    trips = v.Trips,
                    closedTrips = v.ClosedTrips,
                    deliveredStops = v.DeliveredStops,
                    failedStops = v.FailedStops,
                    successRatePercent = v.SuccessRatePercent,
                    distanceKm = v.DistanceKm,
                    fuelAmount = v.FuelAmount
                }).ToList(),
                totals = new
                {
                    trips = report.Trips,
                    closedTrips = report.ClosedTrips,
                    deliveredStops = report.DeliveredStops,
                    failedStops = report.FailedStops,
                    successRatePercent = report.SuccessRatePercent,
                    collectedTotal = report.CollectedTotal,
                    shortageQuantity = report.ShortageQuantity,
                    distanceKm = report.DistanceKm,
                    fuelAmount = report.FuelAmount
                }
            });
        }).RequirePermission("distribution.reports.view");

        app.MapGet("/api/v1/distribution/alerts", async (
            HasebDbContext db, HttpContext context) =>
        {
            var alerts = await TripClosingService.AlertsAsync(
                db, closingSettings, context.RequestAborted);
            return Results.Ok(new
            {
                items = alerts.Select(a => new
                {
                    type = a.Type,
                    typeLabel = a.TypeLabel,
                    severity = a.Severity,
                    severityLabel = a.SeverityLabel,
                    title = a.Title,
                    message = a.Message,
                    tripId = a.TripId,
                    tripNumber = a.TripNumber,
                    driverName = a.DriverName,
                    vehiclePlate = a.VehiclePlate,
                    amount = a.Amount,
                    ageHours = a.AgeHours
                }).ToList(),
                total = alerts.Count,
                criticalCount = alerts.Count(a => a.Severity == "Critical")
            });
        }).RequirePermission("distribution.reports.view");
    }

    private static CollectAtStopRequest CollectRequest(
        CollectStopInput input, HttpRequest request) => new(
        input.Amount, input.Method,
        input.Allocations?.Select(a =>
            new PaymentAllocationRequest(a.InvoiceId, a.Amount)).ToList(),
        input.Cheque is null
            ? null
            : new ChequeDetails(input.Cheque.ChequeNumber,
                input.Cheque.BankName, input.Cheque.DueDate),
        input.Reference, input.Notes,
        IdempotencyKey(request, input.IdempotencyKey));
}
