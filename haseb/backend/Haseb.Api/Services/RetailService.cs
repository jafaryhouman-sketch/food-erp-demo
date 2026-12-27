using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

public record PosLineInput(int ProductId, decimal Quantity);
public record PosSaleInput(int ShiftId, List<PosLineInput>? Lines,
    decimal CashAmount, decimal CardAmount, decimal DiscountAmount = 0,
    string? IdempotencyKey = null);
public record RetailResult<T>(T? Value, string? Error = null, int Status = 200);

public static class RetailService
{
    private static decimal Money(decimal v) => Math.Round(v, 2);
    private static RetailResult<T> Bad<T>(string e) => new(default, e, 400);
    private static RetailResult<T> Conflict<T>(string e) => new(default, e, 409);
    private static RetailResult<T> NotFound<T>(string e) => new(default, e, 404);

    public static async Task<RetailResult<PosShift>> OpenShiftAsync(
        HasebDbContext db, int warehouseId, decimal openingCash,
        ActorContext actor, CancellationToken ct = default)
    {
        if (openingCash < 0) return Bad<PosShift>("موجودی اول شیفت نمی‌تواند منفی باشد.");
        var warehouse = await InventoryService.ResolveWarehouseAsync(
            db, warehouseId > 0 ? warehouseId : null, ct);
        if (warehouse is null || !warehouse.IsActive || warehouse.Type != WarehouseTypes.Main)
            return Bad<PosShift>("انبار فروش معتبر و فعال نیست.");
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
        ActorContext actor, CancellationToken ct = default)
    {
        if (input.Lines is null || input.Lines.Count == 0)
            return Bad<PosSale>("سبد فروش خالی است.");
        if (input.CashAmount < 0 || input.CardAmount < 0 || input.DiscountAmount < 0)
            return Bad<PosSale>("مبلغ پرداخت و تخفیف نمی‌تواند منفی باشد.");
        var key = string.IsNullOrWhiteSpace(input.IdempotencyKey) ? null : input.IdempotencyKey.Trim();
        if (key is not null)
        {
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null) return new(replay);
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

        await InventoryService.LockWarehouseProductsAsync(db,
            grouped.Select(l => (shift.WarehouseId, l.ProductId)), ct);
        if (key is not null)
        {
            var replay = await db.PosSales.Include(s => s.Lines)
                .SingleOrDefaultAsync(s => s.IdempotencyKey == key, ct);
            if (replay is not null) { await tx.CommitAsync(ct); return new(replay); }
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
            sale.Id.ToString(), afterJson: AuditService.Json(new { sale.Number, sale.Total, sale.CashAmount, sale.CardAmount }), ct: ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(sale);
    }

    public static async Task<RetailResult<PosSale>> ReturnAsync(
        HasebDbContext db, int originalSaleId, int shiftId, string? reason,
        ActorContext actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Bad<PosSale>("دلیل برگشت فروش الزامی است.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var original = await db.PosSales.Include(s => s.Lines)
            .SingleOrDefaultAsync(s => s.Id == originalSaleId, ct);
        if (original is null) return NotFound<PosSale>("فروش اصلی پیدا نشد.");
        if (original.Kind != "Sale") return Bad<PosSale>("سند برگشتی دوباره برگشت نمی‌خورد.");
        if (await db.PosSales.AnyAsync(s => s.OriginalSaleId == originalSaleId && s.Kind == "Return", ct))
            return Conflict<PosSale>("این فروش قبلاً برگشت خورده است.");
        var shift = await db.PosShifts.SingleOrDefaultAsync(s => s.Id == shiftId, ct);
        if (shift is null || shift.Status != "Open")
            return Conflict<PosSale>("برای برگشت، شیفت باز لازم است.");
        if (shift.WarehouseId != original.WarehouseId)
            return Bad<PosSale>("برگشت باید در همان انبار فروش ثبت شود.");

        var ret = new PosSale
        {
            ShiftId = shift.Id, WarehouseId = shift.WarehouseId, Kind = "Return",
            OriginalSaleId = original.Id, Subtotal = original.Subtotal,
            DiscountAmount = original.DiscountAmount, TaxAmount = original.TaxAmount,
            Total = original.Total, CashAmount = original.CashAmount,
            CardAmount = original.CardAmount, Reason = reason.Trim(),
            CreatedByUserId = actor.UserId,
            Lines = original.Lines.Select(l => new PosSaleLine
            {
                ProductId = l.ProductId, ProductCode = l.ProductCode,
                ProductName = l.ProductName, Quantity = l.Quantity,
                UnitPrice = l.UnitPrice, TaxRatePercent = l.TaxRatePercent,
                LineTotal = l.LineTotal
            }).ToList()
        };
        db.PosSales.Add(ret);
        await db.SaveChangesAsync(ct);
        ret.Number = $"POSR-{ret.Id:D6}";
        // برگشت به همان بچ‌هایی که فروش از آن‌ها کم کرده بود.
        var originalMovements = await db.StockMovements
            .Where(m => m.ReferenceType == "PosSale" && m.ReferenceId == original.Id && m.Type == "out")
            .ToListAsync(ct);
        foreach (var movement in originalMovements)
        {
            var balance = await db.InventoryBalances.SingleAsync(b =>
                b.WarehouseId == movement.WarehouseId && b.ProductId == movement.ProductId
                && b.StockBatchId == movement.StockBatchId, ct);
            balance.Quantity += movement.Quantity;
            balance.UpdatedAt = DateTime.UtcNow;
            db.StockMovements.Add(new StockMovement
            {
                ProductId = movement.ProductId, Type = "in",
                MovementType = MovementTypes.ReturnToStock,
                WarehouseId = movement.WarehouseId, StockBatchId = movement.StockBatchId,
                Quantity = movement.Quantity, BalanceAfter = balance.Quantity,
                Description = $"برگشت فروش صندوق {ret.Number}: {ret.Reason}",
                ReferenceType = "PosSale", ReferenceId = ret.Id,
                OriginalQuantity = movement.Quantity, CreatedByUserId = actor.UserId,
                ReversalOfMovementId = movement.Id
            });
        }
        await db.SaveChangesAsync(ct);
        await PostTreasuryAsync(db, ret, actor, ct);
        await AuditService.AppendAsync(db, actor, "pos.sale.return", "PosSale",
            ret.Id.ToString(), reason: ret.Reason,
            afterJson: AuditService.Json(new { ret.Number, Original = original.Number, ret.Total }), ct: ct);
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

    // ---- انبارگردانی تصویری ----
    public static async Task<decimal> ExpectedSlotQuantityAsync(
        HasebDbContext db, ShelfSlot slot, CancellationToken ct = default)
    {
        var physical = await db.InventoryBalances
            .Where(b => b.WarehouseId == slot.WarehouseId && b.ProductId == slot.ProductId)
            .SumAsync(b => b.Quantity, ct);
        return Math.Min(slot.Capacity, Math.Max(0, physical));
    }

    public static async Task<RetailResult<VisualCountSession>> CreateVisualSessionAsync(
        HasebDbContext db, int warehouseId, string? mediaReference, string? note,
        List<(int SlotId, decimal Observed, string? Method, decimal? Confidence, string? Note)> counts,
        ActorContext actor, CancellationToken ct = default)
    {
        if (counts.Count == 0) return Bad<VisualCountSession>("حداقل یک قفسه باید شمارش شود.");
        var slots = await db.ShelfSlots.Where(s => s.IsActive
            && counts.Select(c => c.SlotId).Contains(s.Id)).ToListAsync(ct);
        if (slots.Count != counts.Select(c => c.SlotId).Distinct().Count())
            return NotFound<VisualCountSession>("یکی از قفسه‌ها پیدا نشد یا غیرفعال است.");
        if (slots.Any(s => s.WarehouseId != warehouseId))
            return Bad<VisualCountSession>("همه قفسه‌ها باید از یک انبار باشند.");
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
            session.Lines.Add(new VisualCountLine
            {
                ShelfSlotId = slot.Id, ProductId = slot.ProductId,
                Capacity = slot.Capacity,
                ExpectedQuantity = await ExpectedSlotQuantityAsync(db, slot, ct),
                ObservedQuantity = count.Observed,
                CountMethod = count.Method == "AiAssisted" ? "AiAssisted" : "Manual",
                ConfidencePercent = count.Confidence, Note = count.Note
            });
        }
        db.VisualCountSessions.Add(session);
        await db.SaveChangesAsync(ct);
        session.Number = $"VIS-{session.Id:D6}";
        await AuditService.AppendAsync(db, actor, "visual.session.submit", "VisualCountSession",
            session.Id.ToString(), afterJson: AuditService.Json(new
            {
                session.Number,
                Lines = session.Lines.Select(l => new { l.ShelfSlotId, l.ExpectedQuantity, l.ObservedQuantity, l.Variance })
            }), ct: ct);
        await db.SaveChangesAsync(ct);
        return new(session);
    }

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
        if (approve)
        {
            // سند اصلاحی فقط برای مغایرت، با گردش انبار و دلیل؛ موجودی
            // مستقیم ویرایش نمی‌شود. کسری از بچ‌های FEFO کم و اضافه به
            // نزدیک‌ترین بچ فعال اضافه می‌شود.
            foreach (var line in session.Lines.Where(l => l.Variance != 0))
            {
                await InventoryService.LockWarehouseProductAsync(
                    db, session.WarehouseId, line.ProductId, ct);
                var balances = await InventoryService.FefoBalancesAsync(
                    db, session.WarehouseId, line.ProductId, true, ct);
                if (line.Variance < 0)
                {
                    var remaining = -line.Variance;
                    foreach (var balance in balances)
                    {
                        if (remaining <= 0) break;
                        var take = Math.Min(remaining,
                            Math.Max(0, balance.Quantity - balance.ReservedQuantity));
                        if (take <= 0) continue;
                        balance.Quantity -= take;
                        balance.UpdatedAt = DateTime.UtcNow;
                        remaining -= take;
                        db.StockMovements.Add(Adjustment(session, line, balance, "out", take, actor));
                    }
                    if (remaining > 0)
                        return Conflict<VisualCountSession>(
                            "موجودی قابل اصلاح برای کسری ثبت‌شده کافی نیست؛ شمارش را بازبینی کنید.");
                }
                else
                {
                    var balance = balances.FirstOrDefault();
                    if (balance is null)
                        return Conflict<VisualCountSession>(
                            "برای اضافه‌ی مشاهده‌شده بچ فعالی وجود ندارد؛ اول رسید انبار ثبت کنید.");
                    balance.Quantity += line.Variance;
                    balance.UpdatedAt = DateTime.UtcNow;
                    db.StockMovements.Add(Adjustment(session, line, balance, "in", line.Variance, actor));
                }
            }
        }
        await AuditService.AppendAsync(db, actor,
            approve ? "visual.session.approve" : "visual.session.reject",
            "VisualCountSession", session.Id.ToString(), reason: reason,
            afterJson: AuditService.Json(new { session.Number, session.Status }), ct: ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(session);
    }

    private static StockMovement Adjustment(VisualCountSession session,
        VisualCountLine line, InventoryBalance balance, string type,
        decimal quantity, ActorContext actor) => new()
    {
        ProductId = line.ProductId, Type = type,
        MovementType = type == "in" ? MovementTypes.AdjustmentIn : MovementTypes.AdjustmentOut,
        WarehouseId = session.WarehouseId, StockBatchId = balance.StockBatchId,
        Quantity = quantity, BalanceAfter = balance.Quantity,
        Description = $"اصلاح انبارگردانی تصویری {session.Number} (مورد انتظار {line.ExpectedQuantity:0.###}، مشاهده {line.ObservedQuantity:0.###})",
        ReferenceType = "VisualCountSession", ReferenceId = session.Id,
        OriginalQuantity = quantity, CreatedByUserId = actor.UserId
    };
}
