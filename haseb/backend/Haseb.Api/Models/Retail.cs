namespace Haseb.Api.Models;

// صندوق فروشگاهی خرده‌فروشی و انبارگردانی تصویری روزانه.
// فروش صندوق سند نهایی است: حذف نمی‌شود، برگشت با سند برگشتی جدا
// ثبت می‌شود و خروج کالا همیشه با گردش انبار FEFO همراه است.
public class PosShift
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int WarehouseId { get; set; }
    public int CashierUserId { get; set; }
    public decimal OpeningCash { get; set; }
    public decimal? CountedCash { get; set; }
    public decimal? ExpectedCash { get; set; }
    public decimal? CashDifference { get; set; }
    public string Status { get; set; } = "Open"; // Open | Closed
    public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ClosedAt { get; set; }
    public Warehouse? Warehouse { get; set; }
}

public class PosSale
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int ShiftId { get; set; }
    public int WarehouseId { get; set; }
    // Sale | Return
    public string Kind { get; set; } = "Sale";
    public int? OriginalSaleId { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    // دلیل تخفیف و تأییدکننده‌ی تخفیف بالاتر از سقف (ممیزی امنیتی).
    public string? DiscountReason { get; set; }
    public int? DiscountApprovedByUserId { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal Total { get; set; }
    public decimal CashAmount { get; set; }
    public decimal CardAmount { get; set; }
    public decimal ChangeAmount { get; set; }
    public string? Reason { get; set; }
    public string? IdempotencyKey { get; set; }
    public int CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public PosShift? Shift { get; set; }
    public List<PosSaleLine> Lines { get; set; } = new();
}

public class PosSaleLine
{
    public int Id { get; set; }
    public int PosSaleId { get; set; }
    public int ProductId { get; set; }
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal TaxRatePercent { get; set; }
    public decimal LineTotal { get; set; }
    public PosSale? PosSale { get; set; }
    public Product? Product { get; set; }
}

// جای مشخص یک کالا روی قفسه/استند/یخچال با ظرفیت پیش‌فرض؛ مبنای
// مقایسه‌ی مشاهده‌ی روزانه با موجودی مورد انتظار صندوق.
public class ShelfSlot
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    public string Code { get; set; } = "";
    public string LocationName { get; set; } = "";
    // Shelf | Fridge | Stand
    public string LocationType { get; set; } = "Shelf";
    public int ProductId { get; set; }
    public decimal Capacity { get; set; }
    public decimal LowThreshold { get; set; }
    public string? BaselineMediaReference { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Warehouse? Warehouse { get; set; }
    public Product? Product { get; set; }
}

public class VisualCountSession
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int WarehouseId { get; set; }
    // Draft | Submitted | Approved | Rejected
    public string Status { get; set; } = "Draft";
    public string? MediaReference { get; set; }
    public string? Note { get; set; }
    public int CreatedByUserId { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SubmittedAt { get; set; }
    public DateTime? DecidedAt { get; set; }
    public Warehouse? Warehouse { get; set; }
    public List<VisualCountLine> Lines { get; set; } = new();
}

public class VisualCountLine
{
    public int Id { get; set; }
    public int VisualCountSessionId { get; set; }
    public int ShelfSlotId { get; set; }
    public int ProductId { get; set; }
    public decimal Capacity { get; set; }
    public decimal ExpectedQuantity { get; set; }
    public decimal ObservedQuantity { get; set; }
    public decimal Variance => ObservedQuantity - ExpectedQuantity;
    // Manual | AiAssisted (پیشنهاد مدل، تأیید انسانی) — بدون ادعای شمارش خودکار قطعی
    public string CountMethod { get; set; } = "Manual";
    public decimal? ConfidencePercent { get; set; }
    public string? Note { get; set; }
    public VisualCountSession? VisualCountSession { get; set; }
    public ShelfSlot? ShelfSlot { get; set; }
    public Product? Product { get; set; }
}
