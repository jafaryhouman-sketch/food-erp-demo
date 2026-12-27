using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

public record PosLineInput(int ProductId, decimal Quantity);
public record PosSaleInput(int ShiftId, List<PosLineInput>? Lines,
    decimal CashAmount, decimal CardAmount, decimal DiscountAmount = 0,
    string? IdempotencyKey = null,
    // تخفیف بالاتر از سقف: تأیید با دسترسی pos.discount.approve و دلیل.
    string? DiscountReason = null, bool DiscountApproved = false);
public record RetailResult<T>(T? Value, string? Error = null, int Status = 200);

public static class RetailService
{
    private static decimal Money(decimal v) => Math.Round(v, 2);
    private static RetailResult<T> Bad<T>(string e) => new(default, e, 400);
    private static RetailResult<T> Conflict<T>(string e) => new(default, e, 409);
    private static RetailResult<T> NotFound<T>(string e) => new(default, e, 404);

    // ایزولاسیون شعبه‌ای صندوق: کاربر شعبه‌دار فقط انبار شعبه‌ی خودش.
    private static async Task<bool> BranchAllowedAsync(
        HasebDbContext db, int warehouseId, ActorContext actor,
        CancellationToken ct)
    {
        if (actor.BranchId is null) return true;
        var branchId = await db.Warehouses.AsNoTracking()
            .Where(w => w.Id == warehouseId)
            .Select(w => (int?)w.BranchId).SingleOrDefaultAsync(ct);
        return branchId is not null && actor.CanAccessBranch(branchId.Value);
    }

    // قفل سریالی برگشت‌های یک فروش (PostgreSQL) تا دو برگشت هم‌زمان
    // از سقف مقدار فروخته‌شده رد نشوند؛ یکتایی کلید ضدتکرار هم هست.
    private static async Task LockOriginalSaleAsync(
        HasebDbContext db, int originalSaleId, CancellationToken ct)
    {
        if (db.Database.ProviderName?.Contains("Npgsql",
                StringComparison.OrdinalIgnoreCase) != true)
            return;
        await db.Database.ExecuteSqlRawAsync(
            "SELECT pg_advisory_xact_lock({0}, {1})",
            new object[] { 727011, originalSaleId }, ct);
    }

    public static async Task<RetailResult<PosShift>> OpenShiftAsync(
        HasebDbContext db, int warehouseId, decimal openingCash,
        ActorContext actor, CancellationToken ct = default)
    {
        if (openingCash < 0) return Bad<PosShift>("موجودی اول شیفت نمی‌تواند منفی باشد.");
        var warehouse = await InventoryService.ResolveWarehouseAsync(
            db, warehouseId > 0 ? warehouseId : null, ct);
        if (warehouse is null || !warehouse.IsActive || warehouse.Type != WarehouseTypes.Main)
            return Bad<PosShift>("انبار فروش معتبر و فعال نیست.");
        if (!actor.CanAccessBranch(warehouse.BranchId))
            return new(null, "این انبار متعلق به شعبه‌ی شما نیست.", 403);
        if (await db.PosShifts.AnyAsync(s => s.CashierUserId == actor.UserId && s.Status == "Open", ct))
            return Conflict<PosShift>("شما یک شیفت باز دارید؛ اول همان را ببندید.");
        var shift = new PosShift
        {
            WarehouseId = warehouse.Id, CashierUserId = actor.UserId,
            OpeningCash = Money(openingCash)
        };
        db.PosShifts.Add(shift);
        await db.SaveChangesAsync(ct);
        shift.Number = $"SHIFT-{shift.Id:D6}";
        await AuditService.AppendAsync(db, actor, "pos.shift.open", "PosShift",
            shift.Id.ToString(), afterJson: AuditService.Json(new { shift.Number, shift.WarehouseId, shift.OpeningCash }), ct: ct);
        await db.SaveChangesAsync(ct);
        return new(shift);
    }

    public static async Task<RetailResult<PosShift>> CloseShiftAsync(
        HasebDbContext db, int shiftId, decimal countedCash,
        ActorContext actor, CancellationToken ct = default)
    {
        if (countedCash < 0) return Bad<PosShift>("شمارش نقد صندوق نمی‌تواند منفی باشد.");
        var shift = await db.PosShifts.SingleOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null) return NotFound<PosShift>("شیفت پیدا نشد.");
        if (shift.Status != "Open") return Conflict<PosShift>("این شیفت قبلاً بسته شده است.");
        if (shift.CashierUserId != actor.UserId && !actor.HasPermission("pos.report.view"))
            return new(null, "بستن شیفت صندوق‌دار دیگر مجاز نیست.", 403);
        if (!await BranchAllowedAsync(db, shift.WarehouseId, actor, ct))
            return new(null, "این شیفت متعلق به شعبه‌ی شما نیست.", 403);
        var cashNet = await db.PosSales.Where(s => s.ShiftId == shiftId)
            .SumAsync(s => s.Kind == "Return" ? -s.CashAmount : s.CashAmount, ct);
        shift.ExpectedCash = Money(shift.OpeningCash + cashNet);
        shift.CountedCash = Money(countedCash);
        shift.CashDifference = Money(countedCash - shift.ExpectedCash.Value);
        shift.Status = "Closed";
        shift.ClosedAt = DateTime.UtcNow;
        await AuditService.AppendAsync(db, actor, "pos.shift.close", "PosShift",
            shift.Id.ToString(), afterJson: AuditService.Json(new { shift.Number, shift.ExpectedCash, shift.CountedCash, shift.CashDifference }), ct: ct);
        await db.SaveChangesAsync(ct);
        return new(shift);
    }

    public static async Task<RetailResult<PosSale>> SellAsync(
        HasebDbContext db, PosSaleInput input, decimal defaultTaxRate,
        decimal maxDiscountPercent, ActorContext actor,
        CancellationToken ct = default)
    {
        if (input.Lines is null || input.Lines.Count == 0)
            return Bad<PosSale>("سبد فروش خالی است.");
        if (input.CashAmount < 0 || input.CardAmount < 0 || input.DiscountAmount < 0)
            return Bad<PosSale>("مبلغ پرداخت و تخفیف نمی‌تواند منفی باشد.");
        var key = string.IsNullOrWhiteSpace(input.IdempotencyKey) ? null : input.IdempotencyKey.Trim();
        if (key is { Length: > 80 })
            return Bad<PosSale>("کلید ضدتکرار بیش از حد طولانی است.");
        if (key is not null)
        {
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.CreatedByUserId == actor.UserId
                    || actor.HasPermission("pos.report.view")
                    ? new(replay)
                    : Conflict<PosSale>("کلید ضدتکرار قبلاً استفاده شده است.");
        }
        var grouped = input.Lines.GroupBy(l => l.ProductId)
            .Select(g => new PosLineInput(g.Key, g.Sum(x => x.Quantity))).ToList();
        if (grouped.Any(l => l.ProductId <= 0 || l.Quantity <= 0))
            return Bad<PosSale>("کالا و تعداد هر ردیف باید معتبر و مثبت باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var shift = await db.PosShifts.SingleOrDefaultAsync(s => s.Id == input.ShiftId, ct);
        if (shift is null) return NotFound<PosSale>("شیفت پیدا نشد.");
        if (shift.Status != "Open") return Conflict<PosSale>("شیفت بسته است؛ فروش تازه روی آن ثبت نمی‌شود.");
        if (shift.CashierUserId != actor.UserId && !actor.HasPermission("pos.report.view"))
            return new(null, "فروش روی شیفت صندوق‌دار دیگر مجاز نیست.", 403);
        if (!await BranchAllowedAsync(db, shift.WarehouseId, actor, ct))
            return new(null, "این شیفت متعلق به شعبه‌ی شما نیست.", 403);

        await InventoryService.LockWarehouseProductsAsync(db,
            grouped.Select(l => (shift.WarehouseId, l.ProductId)), ct);
        if (key is not null)
        {
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null)
            {
                await tx.CommitAsync(ct);
                return replay.CreatedByUserId == actor.UserId
                    || actor.HasPermission("pos.report.view")
                    ? new(replay)
                    : Conflict<PosSale>("کلید ضدتکرار قبلاً استفاده شده است.");
            }
        }

        var sale = new PosSale
        {
            ShiftId = shift.Id, WarehouseId = shift.WarehouseId, Kind = "Sale",
            DiscountAmount = Money(input.DiscountAmount),
            CashAmount = Money(input.CashAmount), CardAmount = Money(input.CardAmount),
            IdempotencyKey = key, CreatedByUserId = actor.UserId
        };
        var movements = new List<(PosSaleLine Line, List<(InventoryBalance Balance, decimal Take)> Takes)>();
        foreach (var line in grouped)
        {
            var product = await db.Products.SingleOrDefaultAsync(p => p.Id == line.ProductId, ct);
            if (product is null) return NotFound<PosSale>("کالا پیدا نشد.");
            if (!product.IsActive) return Bad<PosSale>($"کالای «{product.Name}» غیرفعال است.");
            // فروش رایگان با قیمت صفر فقط با تأیید تخفیف و دلیل ممکن است.
            if (product.Price <= 0 && !(input.DiscountApproved
                    && actor.HasPermission("pos.discount.approve")
                    && !string.IsNullOrWhiteSpace(input.DiscountReason)))
                return Bad<PosSale>(
                    $"قیمت کالای «{product.Name}» صفر است؛ فروش آن تأیید تخفیف با دلیل می‌خواهد.");
            await ReservationService.ExpireOverdueCoreAsync(db, shift.WarehouseId, new[] { product.Id }, ct);
            var balances = await InventoryService.FefoBalancesAsync(
                db, shift.WarehouseId, product.Id, false, ct);
            var available = balances.Sum(b => Math.Max(0, b.Quantity - b.ReservedQuantity));
            if (available < line.Quantity)
                return Conflict<PosSale>($"موجودی قابل فروش «{product.Name}» کافی نیست: {available:0.###} {product.Unit}.");
            var taxRate = product.TaxRatePercent ?? defaultTaxRate;
            var lineNet = Money(line.Quantity * product.Price);
            var lineTax = Money(lineNet * taxRate / 100m);
            var saleLine = new PosSaleLine
            {
                ProductId = product.Id, ProductCode = product.Code,
                ProductName = product.Name, Quantity = line.Quantity,
                UnitPrice = product.Price, TaxRatePercent = taxRate,
                LineTotal = lineNet + lineTax
            };
            sale.Lines.Add(saleLine);
            sale.Subtotal += lineNet;
            sale.TaxAmount += lineTax;
            var takes = new List<(InventoryBalance, decimal)>();
            var remaining = line.Quantity;
            foreach (var balance in balances)
            {
                if (remaining <= 0) break;
                var take = Math.Min(remaining, Math.Max(0, balance.Quantity - balance.ReservedQuantity));
                if (take <= 0) continue;
                takes.Add((balance, take));
                remaining -= take;
            }
            movements.Add((saleLine, takes));
        }
        sale.Subtotal = Money(sale.Subtotal);
        sale.TaxAmount = Money(sale.TaxAmount);
        if (sale.DiscountAmount > sale.Subtotal + sale.TaxAmount)
            return Bad<PosSale>("تخفیف از جمع فاکتور بیشتر است.");
        // سقف تخفیف صندوق: بالاتر از سقف فقط با دسترسی تأیید و دلیل؛
        // هر تخفیفی دلیل می‌خواهد تا در ممیزی قابل پیگیری باشد.
        var gross = sale.Subtotal + sale.TaxAmount;
        var discountPercent = gross > 0
            ? sale.DiscountAmount / gross * 100m : 0m;
        if (sale.DiscountAmount > 0
            && string.IsNullOrWhiteSpace(input.DiscountReason))
            return Bad<PosSale>("برای تخفیف صندوق دلیل الزامی است.");
        if (discountPercent > maxDiscountPercent
            && !(input.DiscountApproved
                && actor.HasPermission("pos.discount.approve")))
            return new(null,
                $"تخفیف صندوق ({discountPercent:0.##}٪) از سقف بدون تأیید ({maxDiscountPercent:0.##}٪) بیشتر است؛ تأیید مدیر مغازه با دلیل لازم است.",
                403);
        sale.DiscountReason = string.IsNullOrWhiteSpace(input.DiscountReason)
            ? null : input.DiscountReason.Trim();
        sale.DiscountApprovedByUserId =
            discountPercent > maxDiscountPercent ? actor.UserId : null;
        sale.Total = Money(sale.Subtotal + sale.TaxAmount - sale.DiscountAmount);
        var paid = sale.CashAmount + sale.CardAmount;
        if (paid < sale.Total)
            return Bad<PosSale>($"پرداخت کامل نیست: جمع فاکتور {sale.Total:0} تومان و پرداخت {paid:0} تومان است.");
        if (sale.CardAmount > sale.Total)
            return Bad<PosSale>("مبلغ کارت از جمع فاکتور بیشتر است؛ اضافه فقط نقدی برگشت داده می‌شود.");
        sale.ChangeAmount = Money(paid - sale.Total);
        // نقد خالص داخل صندوق می‌ماند؛ برگشت پول به مشتری از نقد کم می‌شود.
        sale.CashAmount = Money(sale.CashAmount - sale.ChangeAmount);

        db.PosSales.Add(sale);
        await db.SaveChangesAsync(ct);
        sale.Number = $"POS-{sale.Id:D6}";
        foreach (var (line, takes) in movements)
            foreach (var (balance, take) in takes)
            {
                balance.Quantity -= take;
                balance.UpdatedAt = DateTime.UtcNow;
                db.StockMovements.Add(new StockMovement
                {
                    ProductId = line.ProductId, Type = "out",
                    MovementType = MovementTypes.SalesIssue,
                    WarehouseId = shift.WarehouseId, StockBatchId = balance.StockBatchId,
                    Quantity = take, BalanceAfter = balance.Quantity,
                    Description = $"فروش صندوق {sale.Number}",
                    ReferenceType = "PosSale", ReferenceId = sale.Id,
                    OriginalQuantity = take, CreatedByUserId = actor.UserId,
                    IdempotencyKey = key is null ? null : $"{key}:m:{line.ProductId}:{balance.StockBatchId}"
                });
            }
        await db.SaveChangesAsync(ct);
        await PostTreasuryAsync(db, sale, actor, ct);
        await AuditService.AppendAsync(db, actor, "pos.sale.create", "PosSale",
            sale.Id.ToString(), reason: sale.DiscountReason,
            afterJson: AuditService.Json(new
            {
                sale.Number, sale.Total, sale.CashAmount, sale.CardAmount,
                sale.DiscountAmount, discountPercent,
                sale.DiscountApprovedByUserId, sale.WarehouseId
            }), ct: ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(sale);
    }

    // برگشت فروش صندوق، کامل یا جزئی (ردیف‌های مشخص با مقدار)، با کلید
    // ضدتکرار و قفل روی فروش اصلی: تکرار همان کلید همان سند برگشتی را
    // برمی‌گرداند و مجموع برگشت‌ها هرگز از مقدار فروخته‌شده رد نمی‌شود.
    // بدون ردیف یعنی برگشت همه‌ی باقی‌مانده‌ی برگشت‌نخورده.
    public static async Task<RetailResult<PosSale>> ReturnAsync(
        HasebDbContext db, int originalSaleId, int shiftId, string? reason,
        ActorContext actor, CancellationToken ct = default,
        List<PosLineInput>? lines = null, string? idempotencyKey = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Bad<PosSale>("دلیل برگشت فروش الزامی است.");
        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? null : idempotencyKey.Trim();
        if (key is { Length: > 80 })
            return Bad<PosSale>("کلید ضدتکرار بیش از حد طولانی است.");
        if (key is not null)
        {
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null)
                return replay.Kind == "Return"
                    && replay.OriginalSaleId == originalSaleId
                    && (replay.CreatedByUserId == actor.UserId
                        || actor.HasPermission("pos.report.view"))
                    ? new(replay)
                    : Conflict<PosSale>("کلید ضدتکرار قبلاً استفاده شده است.");
        }
        var requested = lines is { Count: > 0 }
            ? lines.GroupBy(l => l.ProductId)
                .Select(g => new PosLineInput(g.Key, g.Sum(x => x.Quantity)))
                .ToList()
            : null;
        if (requested is not null
            && requested.Any(l => l.ProductId <= 0 || l.Quantity <= 0))
            return Bad<PosSale>("کالا و مقدار برگشت هر ردیف باید مثبت باشد.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockOriginalSaleAsync(db, originalSaleId, ct);
        if (key is not null)
        {
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null)
            {
                await tx.CommitAsync(ct);
                return replay.Kind == "Return"
                    && replay.OriginalSaleId == originalSaleId
                    ? new(replay)
                    : Conflict<PosSale>("کلید ضدتکرار قبلاً استفاده شده است.");
            }
        }
        var original = await db.PosSales.Include(s => s.Lines)
            .SingleOrDefaultAsync(s => s.Id == originalSaleId, ct);
        if (original is null) return NotFound<PosSale>("فروش اصلی پیدا نشد.");
        if (original.Kind != "Sale") return Bad<PosSale>("سند برگشتی دوباره برگشت نمی‌خورد.");
        var shift = await db.PosShifts.SingleOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null || shift.Status != "Open")
            return Conflict<PosSale>("برای برگشت، شیفت باز لازم است.");
        if (shift.WarehouseId != original.WarehouseId)
            return Bad<PosSale>("برگشت باید در همان انبار فروش ثبت شود.");
        if (shift.CashierUserId != actor.UserId
            && !actor.HasPermission("pos.report.view"))
            return new(null, "برگشت روی شیفت صندوق‌دار دیگر مجاز نیست.", 403);
        if (!await BranchAllowedAsync(db, shift.WarehouseId, actor, ct))
            return new(null, "این شیفت متعلق به شعبه‌ی شما نیست.", 403);

        var priorReturns = await db.PosSales.Include(s => s.Lines)
            .Where(s => s.OriginalSaleId == originalSaleId && s.Kind == "Return")
            .ToListAsync(ct);
        var returnedByProduct = priorReturns.SelectMany(s => s.Lines)
            .GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
        var soldByProduct = original.Lines.GroupBy(l => l.ProductId)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));

        var effective = requested ?? soldByProduct
            .Select(kv => new PosLineInput(kv.Key,
                kv.Value - returnedByProduct.GetValueOrDefault(kv.Key)))
            .Where(l => l.Quantity > 0).ToList();
        if (effective.Count == 0)
            return Conflict<PosSale>("این فروش قبلاً به‌طور کامل برگشت خورده است.");
        foreach (var line in effective)
        {
            if (!soldByProduct.TryGetValue(line.ProductId, out var sold))
                return Bad<PosSale>("کالای برگشتی در فروش اصلی نیست.");
            var remainingQty = sold - returnedByProduct.GetValueOrDefault(line.ProductId);
            if (line.Quantity > remainingQty)
                return Conflict<PosSale>(
                    $"مقدار برگشت از باقی‌مانده‌ی برگشت‌نخورده ({remainingQty:0.###}) بیشتر است.");
        }
        var completesReturn = soldByProduct.All(kv =>
            returnedByProduct.GetValueOrDefault(kv.Key)
            + effective.Where(l => l.ProductId == kv.Key).Sum(l => l.Quantity)
            >= kv.Value);

        // قفل موجودی همان انبار+کالاها پیش از برگشت به بچ‌ها.
        await InventoryService.LockWarehouseProductsAsync(db,
            effective.Select(l => (shift.WarehouseId, l.ProductId)), ct);

        var ret = new PosSale
        {
            ShiftId = shift.Id, WarehouseId = shift.WarehouseId, Kind = "Return",
            OriginalSaleId = original.Id, Reason = reason.Trim(),
            IdempotencyKey = key, CreatedByUserId = actor.UserId
        };
        foreach (var line in effective)
        {
            var soldLine = original.Lines.First(l => l.ProductId == line.ProductId);
            var lineNet = Money(line.Quantity * soldLine.UnitPrice);
            var lineTax = Money(lineNet * soldLine.TaxRatePercent / 100m);
            ret.Lines.Add(new PosSaleLine
            {
                ProductId = soldLine.ProductId,
                ProductCode = soldLine.ProductCode,
                ProductName = soldLine.ProductName, Quantity = line.Quantity,
                UnitPrice = soldLine.UnitPrice,
                TaxRatePercent = soldLine.TaxRatePercent,
                LineTotal = lineNet + lineTax
            });
            ret.Subtotal += lineNet;
            ret.TaxAmount += lineTax;
        }
        ret.Subtotal = Money(ret.Subtotal);
        ret.TaxAmount = Money(ret.TaxAmount);
        // سهم تخفیف و نقد/کارت متناسب؛ برگشتِ کامل‌کننده باقی‌مانده‌ی
        // دقیق را می‌گیرد تا گردکردن مغایرت نسازد.
        var alreadyDiscount = priorReturns.Sum(s => s.DiscountAmount);
        var originalGross = original.Subtotal + original.TaxAmount;
        ret.DiscountAmount = completesReturn
            ? Money(original.DiscountAmount - alreadyDiscount)
            : Money(Math.Min(original.DiscountAmount - alreadyDiscount,
                originalGross > 0
                    ? original.DiscountAmount
                        * (ret.Subtotal + ret.TaxAmount) / originalGross
                    : 0m));
        ret.Total = Money(ret.Subtotal + ret.TaxAmount - ret.DiscountAmount);
        if (completesReturn)
        {
            ret.CashAmount = Money(original.CashAmount
                - priorReturns.Sum(s => s.CashAmount));
            ret.CardAmount = Money(ret.Total - ret.CashAmount);
        }
        else
        {
            ret.CashAmount = original.Total > 0
                ? Money(ret.Total * original.CashAmount / original.Total) : ret.Total;
            ret.CardAmount = Money(ret.Total - ret.CashAmount);
        }
        if (ret.CashAmount < 0 || ret.CardAmount < 0)
            return Conflict<PosSale>("تخصیص برگشت نقد/کارت معتبر نیست؛ سند را بازبینی کنید.");

        db.PosSales.Add(ret);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (key is not null)
        {
            // مسابقه‌ی همان کلید ضدتکرار: سند برنده برگردانده می‌شود.
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null && replay.Kind == "Return"
                && replay.OriginalSaleId == originalSaleId)
                return new(replay);
            throw;
        }
        ret.Number = $"POSR-{ret.Id:D6}";
        // برگشت به همان بچ‌هایی که فروش از آن‌ها کم کرده بود، به اندازه‌ی
        // باقی‌مانده‌ی هر گردش اصلی پس از برگشت‌های قبلی.
        var originalMovements = await db.StockMovements
            .Where(m => m.ReferenceType == "PosSale" && m.ReferenceId == original.Id && m.Type == "out")
            .OrderBy(m => m.Id).ToListAsync(ct);
        var originalMovementIds = originalMovements.Select(m => m.Id).ToList();
        var returnedByMovement = (await db.StockMovements.AsNoTracking()
            .Where(m => m.ReversalOfMovementId != null
                && originalMovementIds.Contains(m.ReversalOfMovementId.Value))
            .ToListAsync(ct))
            .GroupBy(m => m.ReversalOfMovementId!.Value)
            .ToDictionary(g => g.Key, g => g.Sum(m => m.Quantity));
        foreach (var line in effective)
        {
            var remaining = line.Quantity;
            foreach (var movement in originalMovements
                         .Where(m => m.ProductId == line.ProductId))
            {
                if (remaining <= 0) break;
                var movementRemaining = movement.Quantity
                    - returnedByMovement.GetValueOrDefault(movement.Id);
                var take = Math.Min(remaining, movementRemaining);
                if (take <= 0) continue;
                var balance = await db.InventoryBalances.SingleAsync(b =>
                    b.WarehouseId == movement.WarehouseId && b.ProductId == movement.ProductId
                    && b.StockBatchId == movement.StockBatchId, ct);
                balance.Quantity += take;
                balance.UpdatedAt = DateTime.UtcNow;
                db.StockMovements.Add(new StockMovement
                {
                    ProductId = movement.ProductId, Type = "in",
                    MovementType = MovementTypes.ReturnToStock,
                    WarehouseId = movement.WarehouseId, StockBatchId = movement.StockBatchId,
                    Quantity = take, BalanceAfter = balance.Quantity,
                    Description = $"برگشت فروش صندوق {ret.Number}: {ret.Reason}",
                    ReferenceType = "PosSale", ReferenceId = ret.Id,
                    OriginalQuantity = take, CreatedByUserId = actor.UserId,
                    ReversalOfMovementId = movement.Id,
                    IdempotencyKey = key is null ? null
                        : $"{key}:m:{movement.Id}"
                });
                remaining -= take;
            }
            if (remaining > 0)
                return Conflict<PosSale>(
                    "گردش خروج فروش اصلی برای برگشت کامل پیدا نشد؛ سند را بازبینی کنید.");
        }
        await db.SaveChangesAsync(ct);
        await PostTreasuryAsync(db, ret, actor, ct);
        await AuditService.AppendAsync(db, actor, "pos.sale.return", "PosSale",
            ret.Id.ToString(), reason: ret.Reason,
            afterJson: AuditService.Json(new
            {
                ret.Number, Original = original.Number, ret.Total,
                ret.CashAmount, ret.CardAmount, partial = !completesReturn,
                lines = ret.Lines.Select(l => new { l.ProductId, l.Quantity }).ToArray()
            }), ct: ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(ret);
    }

    private static async Task PostTreasuryAsync(
        HasebDbContext db, PosSale sale, ActorContext actor, CancellationToken ct)
    {
        var sign = sale.Kind == "Return" ? -1m : 1m;
        if (sale.CashAmount > 0)
        {
            var cash = await db.TreasuryAccounts
                .Where(a => a.IsActive && a.Type == TreasuryAccountTypes.Cash)
                .OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id)
                .FirstOrDefaultAsync(ct);
            if (cash is not null)
                await FinanceService.PostEntryAsync(db, cash, "PosCash", "PosSale",
                    sale.Id, sale.Number, sign * sale.CashAmount, sale.CreatedAt,
                    sale.Kind == "Return" ? "برگشت نقد فروش صندوق" : "دریافت نقد فروش صندوق",
                    ct, actor: actor, allowNegativeOverride: sale.Kind == "Return");
        }
        if (sale.CardAmount > 0)
        {
            var bank = await db.TreasuryAccounts
                .Where(a => a.IsActive && a.Type == TreasuryAccountTypes.Bank)
                .OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id)
                .FirstOrDefaultAsync(ct);
            if (bank is not null)
                await FinanceService.PostEntryAsync(db, bank, "PosCard", "PosSale",
                    sale.Id, sale.Number, sign * sale.CardAmount, sale.CreatedAt,
                    sale.Kind == "Return" ? "برگشت کارت فروش صندوق" : "دریافت کارت فروش صندوق",
                    ct, actor: actor, allowNegativeOverride: sale.Kind == "Return");
        }
    }

    // ---- انبارگردانی تصویری (آزمایشی) ----
    // «مورد انتظار قفسه» دفتر قفسه (shelf ledger) نیست: چنین دفتری
    // هنوز وجود ندارد. فقط موجودی فیزیکی انبار بین قفسه‌های فعال همان
    // کالا تخصیص داده می‌شود (بدون دوباره‌شماری) و سقفش ظرفیت است؛
    // کالای پشت مغازه/انبار پشتی در آن هست، پس مغایرت قفسه هرگز به‌تنهایی
    // سند اصلاح موجودی انبار نمی‌سازد. اصلاح واقعی فقط با انبارگردانی
    // دوره‌ای و شمارش کل انبار انجام می‌شود.
    public const string ExpectedBasis =
        "warehouse-allocation-not-shelf-ledger";

    public static async Task<decimal> WarehouseQuantityAsync(
        HasebDbContext db, int warehouseId, int productId,
        CancellationToken ct = default) =>
        Math.Max(0, await db.InventoryBalances
            .Where(b => b.WarehouseId == warehouseId
                && b.ProductId == productId)
            .SumAsync(b => b.Quantity, ct));

    // تخصیص موجودی انبار به قفسه‌ها به ترتیب شناسه؛ جمع مورد انتظار
    // قفسه‌های یک کالا از موجودی انبار بیشتر نمی‌شود.
    public static async Task<Dictionary<int, decimal>>
        ExpectedSlotQuantitiesAsync(
            HasebDbContext db, IReadOnlyList<ShelfSlot> slots,
            CancellationToken ct = default)
    {
        var result = new Dictionary<int, decimal>();
        foreach (var group in slots.GroupBy(s => (s.WarehouseId, s.ProductId)))
        {
            var remaining = await WarehouseQuantityAsync(
                db, group.Key.WarehouseId, group.Key.ProductId, ct);
            foreach (var slot in group.OrderBy(s => s.Id))
            {
                var expected = Math.Min(slot.Capacity, remaining);
                result[slot.Id] = expected;
                remaining -= expected;
            }
        }
        return result;
    }

    public static async Task<decimal> ExpectedSlotQuantityAsync(
        HasebDbContext db, ShelfSlot slot, CancellationToken ct = default)
    {
        var siblings = await db.ShelfSlots.AsNoTracking()
            .Where(s => s.IsActive && s.WarehouseId == slot.WarehouseId
                && s.ProductId == slot.ProductId)
            .ToListAsync(ct);
        if (siblings.All(s => s.Id != slot.Id)) siblings.Add(slot);
        var map = await ExpectedSlotQuantitiesAsync(db, siblings, ct);
        return map.GetValueOrDefault(slot.Id);
    }

    public static async Task<RetailResult<VisualCountSession>> CreateVisualSessionAsync(
        HasebDbContext db, int warehouseId, string? mediaReference, string? note,
        List<(int SlotId, decimal Observed, string? Method, decimal? Confidence, string? Note)> counts,
        ActorContext actor, CancellationToken ct = default)
    {
        if (counts.Count == 0) return Bad<VisualCountSession>("حداقل یک قفسه باید شمارش شود.");
        if (counts.Count > 500)
            return Bad<VisualCountSession>("در هر جلسه حداکثر ۵۰۰ قفسه شمارش می‌شود.");
        var mediaError = MediaReference.Validate(mediaReference, false);
        if (mediaError is not null) return Bad<VisualCountSession>(mediaError);
        var slots = await db.ShelfSlots.Where(s => s.IsActive
            && counts.Select(c => c.SlotId).Contains(s.Id)).ToListAsync(ct);
        if (slots.Count != counts.Select(c => c.SlotId).Distinct().Count())
            return NotFound<VisualCountSession>("یکی از قفسه‌ها پیدا نشد یا غیرفعال است.");
        if (slots.Any(s => s.WarehouseId != warehouseId))
            return Bad<VisualCountSession>("همه قفسه‌ها باید از یک انبار باشند.");
        // مبنای تخصیص همه‌ی قفسه‌های فعال انبار است، نه فقط شمارش‌شده‌ها،
        // تا قفسه‌ی شمارش‌نشده سهمش را به دیگری ندهد.
        var allSlots = await db.ShelfSlots.AsNoTracking()
            .Where(s => s.IsActive && s.WarehouseId == warehouseId)
            .ToListAsync(ct);
        var expected = await ExpectedSlotQuantitiesAsync(db, allSlots, ct);
        var session = new VisualCountSession
        {
            WarehouseId = warehouseId, Status = "Submitted",
            MediaReference = string.IsNullOrWhiteSpace(mediaReference) ? null : mediaReference.Trim(),
            Note = note, CreatedByUserId = actor.UserId, SubmittedAt = DateTime.UtcNow
        };
        foreach (var count in counts)
        {
            var slot = slots.Single(s => s.Id == count.SlotId);
            if (count.Observed < 0 || count.Observed > slot.Capacity)
                return Bad<VisualCountSession>($"مشاهده قفسه {slot.Code} باید بین صفر و ظرفیت {slot.Capacity:0.###} باشد.");
            var method = string.IsNullOrWhiteSpace(count.Method)
                ? "Manual" : count.Method.Trim();
            if (method is not ("Manual" or "AiAssisted"))
                return Bad<VisualCountSession>("روش شمارش باید دستی یا کمک‌مدل (آزمایشی) باشد.");
            // اطمینان ساختگی ممنوع: دستی اطمینان ندارد؛ کمک‌مدل باید
            // اطمینان واقعیِ گزارش‌شده‌ی مدل را بیاورد (کالیبره‌نشده).
            if (method == "AiAssisted"
                && (count.Confidence is null or <= 0 or > 100))
                return Bad<VisualCountSession>(
                    "برای شمارش کمک‌مدل، اطمینان گزارش‌شده‌ی مدل (۱ تا ۱۰۰) لازم است؛ عدد ساختگی نفرستید.");
            session.Lines.Add(new VisualCountLine
            {
                ShelfSlotId = slot.Id, ProductId = slot.ProductId,
                Capacity = slot.Capacity,
                ExpectedQuantity = expected.GetValueOrDefault(slot.Id),
                ObservedQuantity = count.Observed,
                CountMethod = method,
                ConfidencePercent = method == "AiAssisted"
                    ? count.Confidence : null,
                Note = count.Note
            });
        }
        db.VisualCountSessions.Add(session);
        await db.SaveChangesAsync(ct);
        session.Number = $"VIS-{session.Id:D6}";
        await AuditService.AppendAsync(db, actor, "visual.session.submit", "VisualCountSession",
            session.Id.ToString(), afterJson: AuditService.Json(new
            {
                session.Number, expectedBasis = ExpectedBasis,
                stockAdjustmentApplied = false,
                Lines = session.Lines.Select(l => new { l.ShelfSlotId, l.ExpectedQuantity, l.ObservedQuantity, l.Variance })
            }), ct: ct);
        await db.SaveChangesAsync(ct);
        return new(session);
    }

    // تأیید یعنی مغایرت برای پیگیری پذیرفته شد، نه اصلاح موجودی:
    // مشاهده‌ی قفسه با موجودی کل انبار یکی نیست (انبار پشتی، ردیف
    // پشت و جابه‌جایی بین قفسه‌ها دیده نمی‌شود). اصلاح موجودی فقط
    // از مسیر انبارگردانی دوره‌ای با شمارش کل انبار ثبت می‌شود.
    public static async Task<RetailResult<VisualCountSession>> DecideVisualSessionAsync(
        HasebDbContext db, int sessionId, bool approve, string? reason,
        ActorContext actor, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var session = await db.VisualCountSessions.Include(s => s.Lines)
            .SingleOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null) return NotFound<VisualCountSession>("جلسه انبارگردانی پیدا نشد.");
        if (session.Status != "Submitted")
            return Conflict<VisualCountSession>("این جلسه قبلاً تعیین تکلیف شده است.");
        if (approve && session.CreatedByUserId == actor.UserId && !actor.IsSystemAdmin)
            return new(null, "ثبت‌کننده شمارش نمی‌تواند مغایرت خودش را تأیید کند.", 403);
        session.Status = approve ? "Approved" : "Rejected";
        session.ApprovedByUserId = actor.UserId;
        session.DecidedAt = DateTime.UtcNow;
        await AuditService.AppendAsync(db, actor,
            approve ? "visual.session.approve" : "visual.session.reject",
            "VisualCountSession", session.Id.ToString(), reason: reason,
            afterJson: AuditService.Json(new
            {
                session.Number, session.Status,
                expectedBasis = ExpectedBasis,
                stockAdjustmentApplied = false,
                varianceLines = session.Lines.Count(l => l.Variance != 0)
            }), ct: ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(session);
    }

}
