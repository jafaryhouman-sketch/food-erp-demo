using System.Security.Claims;
using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api;

// صندوق فروشگاهی و انبارگردانی تصویری. هر endpoint دسترسی عملیاتی
// جدا دارد و منطق سند/موجودی در RetailService است.
public static class RetailEndpoints
{
    private static ActorContext Actor(HttpContext context) =>
        ActorContext.FromPrincipal(context.User,
            context.Connection.RemoteIpAddress?.ToString(),
            context.TraceIdentifier)
        ?? new ActorContext(0, "", "", [], []);

    private static IResult Error<T>(RetailResult<T> result) =>
        Results.Json(new { error = result.Error }, statusCode: result.Status);

    private static object ShiftBody(PosShift s) => new
    {
        s.Id, s.Number, s.WarehouseId, s.CashierUserId, s.OpeningCash,
        s.CountedCash, s.ExpectedCash, s.CashDifference, s.Status,
        s.OpenedAt, s.ClosedAt
    };

    private static object SaleBody(PosSale s) => new
    {
        s.Id, s.Number, s.ShiftId, s.WarehouseId, s.Kind, s.OriginalSaleId,
        s.Subtotal, s.DiscountAmount, s.DiscountReason,
        s.DiscountApprovedByUserId, s.TaxAmount, s.Total, s.CashAmount,
        s.CardAmount, s.ChangeAmount, s.Reason, s.CreatedAt,
        lines = s.Lines.Select(l => new
        {
            l.Id, l.ProductId, l.ProductCode, l.ProductName, l.Quantity,
            l.UnitPrice, l.TaxRatePercent, l.LineTotal
        })
    };

    public static void MapRetailEndpoints(this WebApplication app, decimal defaultTaxRate,
        decimal maxDiscountPercent = 10m)
    {
        app.MapGet("/api/v1/pos/products", async (string? q, int? warehouseId,
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var actor = Actor(context);
            var query = db.Products.AsNoTracking().Where(p => p.IsActive);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                query = query.Where(p => p.Code == term || p.Barcode == term
                    || p.Name.Contains(term));
            }
            var products = await query.OrderBy(p => p.Name).Take(100).ToListAsync(ct);
            var warehouse = await InventoryService.ResolveWarehouseAsync(
                db, warehouseId, ct);
            // ایزولاسیون شعبه‌ای: انبار شعبه‌ی دیگر موجودی نشان نمی‌دهد؛
            // بدون انبار مشخص، اولین انبار اصلی شعبه‌ی خود کاربر.
            if (warehouse is not null && !actor.CanAccessBranch(warehouse.BranchId))
                return Results.Json(
                    new { error = "این انبار متعلق به شعبه‌ی شما نیست." },
                    statusCode: 403);
            if (warehouseId is null && actor.BranchId is not null)
                warehouse = await db.Warehouses.AsNoTracking()
                    .Where(w => w.BranchId == actor.BranchId.Value
                        && w.IsActive && w.Type == WarehouseTypes.Main)
                    .OrderBy(w => w.Id).FirstOrDefaultAsync(ct);
            var stock = warehouse is null
                ? new Dictionary<int, decimal>()
                : await db.InventoryBalances.AsNoTracking()
                    .Where(b => b.WarehouseId == warehouse.Id)
                    .GroupBy(b => b.ProductId)
                    .Select(g => new { g.Key, Available = g.Sum(b => b.Quantity - b.ReservedQuantity) })
                    .ToDictionaryAsync(x => x.Key, x => x.Available, ct);
            return Results.Ok(new
            {
                warehouseId = warehouse?.Id,
                items = products.Select(p => new
                {
                    p.Id, p.Code, p.Barcode, p.Name, p.Unit, p.Price,
                    available = stock.GetValueOrDefault(p.Id)
                })
            });
        }).RequireAuthorization("perm:pos.view");

        app.MapPost("/api/v1/pos/shifts/open", async (OpenShiftInput input,
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var result = await RetailService.OpenShiftAsync(
                db, input.WarehouseId ?? 0, input.OpeningCash, Actor(context), ct);
            return result.Value is null ? Error(result) : Results.Ok(ShiftBody(result.Value));
        }).RequireAuthorization("perm:pos.shift.manage");

        app.MapGet("/api/v1/pos/shifts/current", async (
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var actor = Actor(context);
            var shift = await db.PosShifts.AsNoTracking()
                .Where(s => s.CashierUserId == actor.UserId && s.Status == "Open")
                .OrderByDescending(s => s.Id).FirstOrDefaultAsync(ct);
            return Results.Ok(new { shift = shift is null ? null : ShiftBody(shift) });
        }).RequireAuthorization("perm:pos.view");

        app.MapPost("/api/v1/pos/shifts/{id:int}/close", async (int id,
            CloseShiftInput input, HasebDbContext db, HttpContext context,
            CancellationToken ct) =>
        {
            var result = await RetailService.CloseShiftAsync(
                db, id, input.CountedCash, Actor(context), ct);
            return result.Value is null ? Error(result) : Results.Ok(ShiftBody(result.Value));
        }).RequireAuthorization("perm:pos.shift.manage");

        app.MapPost("/api/v1/pos/sales", async (PosSaleInput input,
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var result = await RetailService.SellAsync(
                db, input, defaultTaxRate, maxDiscountPercent,
                Actor(context), ct);
            return result.Value is null ? Error(result) : Results.Ok(SaleBody(result.Value));
        }).RequireAuthorization("perm:pos.sell");

        app.MapPost("/api/v1/pos/sales/{id:int}/return", async (int id,
            PosReturnInput input, HasebDbContext db, HttpContext context,
            CancellationToken ct) =>
        {
            var result = await RetailService.ReturnAsync(
                db, id, input.ShiftId, input.Reason, Actor(context), ct,
                input.Lines, input.IdempotencyKey);
            return result.Value is null ? Error(result) : Results.Ok(SaleBody(result.Value));
        }).RequireAuthorization("perm:pos.return");

        app.MapGet("/api/v1/pos/sales", async (DateOnly? date,
            int? page, int? pageSize, HasebDbContext db,
            HttpContext context, CancellationToken ct) =>
        {
            var actor = Actor(context);
            var day = date ?? DateOnly.FromDateTime(DateTime.UtcNow);
            var from = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
            var to = from.AddDays(1);
            var query = db.PosSales.AsNoTracking().Include(s => s.Lines)
                .Where(s => s.CreatedAt >= from && s.CreatedAt < to);
            if (actor.BranchId is not null)
            {
                var branchWarehouseIds = await db.Warehouses.AsNoTracking()
                    .Where(w => w.BranchId == actor.BranchId.Value)
                    .Select(w => w.Id).ToListAsync(ct);
                query = query.Where(s => branchWarehouseIds.Contains(s.WarehouseId));
            }
            var sales = await query
                .OrderByDescending(s => s.Id).ToListAsync(ct);
            var signed = sales.Select(s => s.Kind == "Return" ? -1m : 1m).ToList();
            // جمع‌ها روی کل روز است؛ صفحه‌بندی فقط ردیف‌های نمایشی را می‌برد.
            var (pg, ps) = Pagination.Normalize(page, pageSize, 500, 500);
            var pageSales = Pagination.Requested(page, pageSize)
                ? Pagination.Slice(sales, pg, ps) : sales.Take(500).ToList();
            return Results.Ok(new
            {
                date = day, total = sales.Count, page = pg, pageSize = ps,
                saleCount = sales.Count(s => s.Kind == "Sale"),
                returnCount = sales.Count(s => s.Kind == "Return"),
                grossTotal = sales.Zip(signed).Sum(x => x.Second * x.First.Total),
                cashTotal = sales.Zip(signed).Sum(x => x.Second * x.First.CashAmount),
                cardTotal = sales.Zip(signed).Sum(x => x.Second * x.First.CardAmount),
                taxTotal = sales.Zip(signed).Sum(x => x.Second * x.First.TaxAmount),
                items = pageSales.Select(SaleBody)
            });
        }).RequireAuthorization("perm:pos.report.view");

        // ---- قفسه و انبارگردانی تصویری ----
        app.MapGet("/api/v1/visual/slots", async (int? warehouseId,
            HasebDbContext db, CancellationToken ct) =>
        {
            var warehouse = await InventoryService.ResolveWarehouseAsync(db, warehouseId, ct);
            if (warehouse is null) return Results.Ok(new { items = Array.Empty<object>() });
            var slots = await db.ShelfSlots.AsNoTracking().Include(s => s.Product)
                .Where(s => s.WarehouseId == warehouse.Id && s.IsActive)
                .OrderBy(s => s.LocationName).ThenBy(s => s.Code).ToListAsync(ct);
            var expectedMap = await RetailService
                .ExpectedSlotQuantitiesAsync(db, slots, ct);
            var items = new List<object>();
            foreach (var slot in slots)
            {
                var expected = expectedMap.GetValueOrDefault(slot.Id);
                items.Add(new
                {
                    slot.Id, slot.WarehouseId, slot.Code, slot.LocationName,
                    slot.LocationType, slot.ProductId, slot.Capacity,
                    slot.LowThreshold, slot.BaselineMediaReference,
                    productCode = slot.Product!.Code, productName = slot.Product.Name,
                    unit = slot.Product.Unit, expectedQuantity = expected,
                    warehouseQuantity = await RetailService.WarehouseQuantityAsync(
                        db, slot.WarehouseId, slot.ProductId, ct),
                    expectedBasis = RetailService.ExpectedBasis,
                    shelfLedgerAvailable = false, experimental = true,
                    isLow = expected <= slot.LowThreshold
                });
            }
            return Results.Ok(new
            {
                warehouseId = warehouse.Id, items, total = items.Count,
                experimental = true,
                noteFa = "مورد انتظار، تخصیص موجودی انبار به قفسه‌هاست؛ دفتر قفسه هنوز وجود ندارد و مغایرت قفسه موجودی انبار را اصلاح نمی‌کند."
            });
        }).RequireAuthorization("perm:visual.view");

        app.MapPost("/api/v1/visual/slots", async (ShelfSlotInput input,
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(input.Code)
                || string.IsNullOrWhiteSpace(input.LocationName)
                || input.Capacity <= 0 || input.LowThreshold < 0
                || input.LowThreshold > input.Capacity)
                return Results.Json(new { error = "کد، محل، ظرفیت مثبت و آستانه معتبر الزامی است." }, statusCode: 400);
            var mediaError = MediaReference.Validate(
                input.BaselineMediaReference, false);
            if (mediaError is not null)
                return Results.Json(new { error = mediaError }, statusCode: 400);
            var warehouse = await InventoryService.ResolveWarehouseAsync(db, input.WarehouseId, ct);
            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == input.ProductId, ct);
            if (warehouse is null || product is null)
                return Results.Json(new { error = "انبار یا کالا پیدا نشد." }, statusCode: 404);
            if (await db.ShelfSlots.AnyAsync(s => s.WarehouseId == warehouse.Id && s.Code == input.Code.Trim(), ct))
                return Results.Json(new { error = "کد قفسه در این انبار تکراری است." }, statusCode: 409);
            var slot = new ShelfSlot
            {
                WarehouseId = warehouse.Id, Code = input.Code.Trim(),
                LocationName = input.LocationName.Trim(),
                LocationType = input.LocationType is "Fridge" or "Stand" ? input.LocationType : "Shelf",
                ProductId = product.Id, Capacity = input.Capacity,
                LowThreshold = input.LowThreshold,
                BaselineMediaReference = string.IsNullOrWhiteSpace(input.BaselineMediaReference)
                    ? null : input.BaselineMediaReference.Trim()
            };
            db.ShelfSlots.Add(slot);
            await db.SaveChangesAsync(ct);
            await AuditService.AppendAsync(db, Actor(context), "visual.slot.create",
                "ShelfSlot", slot.Id.ToString(),
                afterJson: AuditService.Json(new { slot.Code, slot.ProductId, slot.Capacity }), ct: ct);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { slot.Id, slot.Code });
        }).RequireAuthorization("perm:visual.manage");

        app.MapPost("/api/v1/visual/sessions", async (VisualSessionInput input,
            HasebDbContext db, HttpContext context, CancellationToken ct) =>
        {
            var warehouse = await InventoryService.ResolveWarehouseAsync(db, input.WarehouseId, ct);
            if (warehouse is null)
                return Results.Json(new { error = "انبار پیدا نشد." }, statusCode: 404);
            var result = await RetailService.CreateVisualSessionAsync(db, warehouse.Id,
                input.MediaReference, input.Note,
                (input.Counts ?? []).Select(c => (c.SlotId, c.ObservedQuantity,
                    c.CountMethod, c.ConfidencePercent, c.Note)).ToList(),
                Actor(context), ct);
            return result.Value is null ? Error(result) : Results.Ok(SessionBody(result.Value));
        }).RequireAuthorization("perm:visual.count");

        app.MapGet("/api/v1/visual/sessions", async (
            int? page, int? pageSize, HasebDbContext db, CancellationToken ct) =>
        {
            var query = db.VisualCountSessions.AsNoTracking()
                .Include(s => s.Lines).ThenInclude(l => l.Product)
                .Include(s => s.Lines).ThenInclude(l => l.ShelfSlot)
                .OrderByDescending(s => s.Id);
            var (pg, ps) = Pagination.Normalize(page, pageSize);
            var total = await query.CountAsync(ct);
            var sessions = Pagination.Requested(page, pageSize)
                ? await query.Skip((pg - 1) * ps).Take(ps).ToListAsync(ct)
                : await query.Take(100).ToListAsync(ct);
            return Results.Ok(new
            {
                items = sessions.Select(SessionBody),
                total, page = pg, pageSize = ps, experimental = true
            });
        }).RequireAuthorization("perm:visual.view");

        app.MapPost("/api/v1/visual/sessions/{id:int}/approve", async (int id,
            VisualDecisionInput input, HasebDbContext db, HttpContext context,
            CancellationToken ct) =>
        {
            var result = await RetailService.DecideVisualSessionAsync(
                db, id, true, input.Reason, Actor(context), ct);
            return result.Value is null ? Error(result) : Results.Ok(SessionBody(result.Value));
        }).RequireAuthorization("perm:visual.approve");

        app.MapPost("/api/v1/visual/sessions/{id:int}/reject", async (int id,
            VisualDecisionInput input, HasebDbContext db, HttpContext context,
            CancellationToken ct) =>
        {
            var result = await RetailService.DecideVisualSessionAsync(
                db, id, false, input.Reason, Actor(context), ct);
            return result.Value is null ? Error(result) : Results.Ok(SessionBody(result.Value));
        }).RequireAuthorization("perm:visual.approve");
    }

    private static object SessionBody(VisualCountSession s) => new
    {
        s.Id, s.Number, s.WarehouseId, s.Status, s.MediaReference, s.Note,
        s.CreatedByUserId, s.ApprovedByUserId, s.CreatedAt, s.SubmittedAt, s.DecidedAt,
        experimental = true, expectedBasis = RetailService.ExpectedBasis,
        shelfLedgerAvailable = false, stockAdjustmentApplied = false,
        imageStored = s.MediaReference is null
            ? (bool?)null : !MediaReference.IsLocalFile(s.MediaReference),
        varianceCount = s.Lines.Count(l => l.Variance != 0),
        lines = s.Lines.Select(l => new
        {
            l.Id, l.ShelfSlotId, slotCode = l.ShelfSlot?.Code,
            locationName = l.ShelfSlot?.LocationName, l.ProductId,
            productCode = l.Product?.Code, productName = l.Product?.Name,
            l.Capacity, l.ExpectedQuantity, l.ObservedQuantity, l.Variance,
            l.CountMethod, l.ConfidencePercent,
            confidenceCalibrated = false, l.Note,
            status = l.ObservedQuantity == 0 ? "Empty"
                : l.Variance < 0 ? "Shortage" : l.Variance > 0 ? "Surplus" : "Ok"
        })
    };

    public record OpenShiftInput(int? WarehouseId, decimal OpeningCash);
    public record CloseShiftInput(decimal CountedCash);
    public record PosReturnInput(int ShiftId, string? Reason,
        List<PosLineInput>? Lines = null, string? IdempotencyKey = null);
    public record ShelfSlotInput(int? WarehouseId, string Code, string LocationName,
        string? LocationType, int ProductId, decimal Capacity, decimal LowThreshold,
        string? BaselineMediaReference);
    public record VisualCountInput(int SlotId, decimal ObservedQuantity,
        string? CountMethod, decimal? ConfidencePercent, string? Note);
    public record VisualSessionInput(int? WarehouseId, string? MediaReference,
        string? Note, List<VisualCountInput>? Counts);
    public record VisualDecisionInput(string? Reason);
}
