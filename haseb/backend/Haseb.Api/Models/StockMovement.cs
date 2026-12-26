namespace Haseb.Api.Models;

public static class MovementTypes
{
    public const string PurchaseReceipt = "PurchaseReceipt";
    // خروج کالا برای برگشت به تأمین‌کننده (فاز C خرید).
    public const string PurchaseReturn = "PurchaseReturn";
    public const string SalesIssue = "SalesIssue";
    public const string TransferOut = "TransferOut";
    public const string TransferIn = "TransferIn";
    public const string ReturnToQuarantine = "ReturnToQuarantine";
    public const string ReturnToStock = "ReturnToStock";
    public const string AdjustmentIn = "AdjustmentIn";
    public const string AdjustmentOut = "AdjustmentOut";
    public const string ExpiryWriteOff = "ExpiryWriteOff";
    public const string DamageWriteOff = "DamageWriteOff";
    public const string OpeningBalance = "OpeningBalance";
}

public class StockMovement
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    // جهت حرکت برای سازگاری با API فعلی: in | out. نوع دقیق سند در MovementType است.
    public string Type { get; set; } = "";
    public string MovementType { get; set; } = MovementTypes.AdjustmentIn;
    // هر گردش همیشه در یک انبار و روی یک بچ ثبت می‌شود.
    public int WarehouseId { get; set; }
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }
    // مانده همان بچ در همان انبار پس از گردش.
    public decimal BalanceAfter { get; set; }
    public string? Description { get; set; }
    // سند مرجع (سفارش، رسید خرید، انتقال، مرجوعی).
    public string? ReferenceType { get; set; }
    public long? ReferenceId { get; set; }
    public int? ReservationAllocationId { get; set; }
    // مقدار و واحدی که کاربر وارد کرده، در کنار مقدار واحد پایه.
    public decimal? OriginalQuantity { get; set; }
    public string? OriginalUnit { get; set; }
    // تا وقتی احراز هویت ساخته نشده خالی می‌ماند.
    public int? CreatedByUserId { get; set; }
    // اصلاح اشتباه با گردش برگشتی و ارجاع به گردش اصلی انجام می‌شود.
    public int? ReversalOfMovementId { get; set; }
    // کلید جلوگیری از ثبت دوباره؛ برای گردش‌های قدیمی و درخواست‌های بدون کلید خالی است.
    public string? IdempotencyKey { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Product? Product { get; set; }
    public Warehouse? Warehouse { get; set; }
    public StockBatch? StockBatch { get; set; }
}
