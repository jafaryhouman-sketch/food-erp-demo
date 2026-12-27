namespace Haseb.Api.Models;

// انبارگردانی دوره‌ای (شمارش فیزیکی) یک انبار: هنگام ساخت، از مانده‌های
// همان لحظه به تفکیک کالا+بچ عکس گرفته می‌شود (ExpectedQuantity)، شمارش
// واقعی روی همان خط‌ها ثبت می‌شود و فقط با تأیید، مغایرت با گردش اصلاحی
// AdjustmentIn/AdjustmentOut و دلیل روی دفتر گردش می‌نشیند؛ موجودی هیچ‌وقت
// مستقیم ویرایش نمی‌شود. ورود دسته‌ای کالا/مشتری از CSV/Excel جدول جدا
// ندارد: پیش‌نمایش بدون نوشتن است و ثبت نهایی همان رکوردهای کالا/مشتری را
// با کد یکتا و ردکردن کد موجود می‌سازد (ضدتکرار با خودِ کد).
public static class StocktakeStatuses
{
    public const string Draft = "Draft";
    public const string Counting = "Counting";
    public const string Approved = "Approved";
    public const string Cancelled = "Cancelled";

    public static bool IsOpen(string status) =>
        status is Draft or Counting;
}

public class StocktakeSession
{
    public int Id { get; set; }
    public string Number { get; set; } = "";
    public int WarehouseId { get; set; }
    // Draft | Counting | Approved | Cancelled
    public string Status { get; set; } = StocktakeStatuses.Draft;
    public string? Note { get; set; }
    // دلیل تأیید/لغو؛ روی گردش‌های اصلاحی هم نوشته می‌شود.
    public string? DecisionReason { get; set; }
    public int CreatedByUserId { get; set; }
    public int? ApprovedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ApprovedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public Warehouse? Warehouse { get; set; }
    public List<StocktakeLine> Lines { get; set; } = new();
}

public class StocktakeLine
{
    public int Id { get; set; }
    public int StocktakeSessionId { get; set; }
    public int ProductId { get; set; }
    public int StockBatchId { get; set; }
    // عکس‌برداری کد/نام کالا و کد بچ در لحظه‌ی ساخت تا گزارش بعد از
    // ویرایش کالا هم همان چیزی را نشان دهد که شمرده شده است.
    public string ProductCode { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string? BatchCode { get; set; }
    // موجودی سیستم در لحظه‌ی ساخت جلسه.
    public decimal ExpectedQuantity { get; set; }
    // شمارش فیزیکی؛ خالی یعنی هنوز شمرده نشده و تأیید ممکن نیست.
    public decimal? CountedQuantity { get; set; }
    public string? Note { get; set; }
    // گردش اصلاحی ساخته‌شده هنگام تأیید (اگر مغایرت صفر بود خالی است).
    public int? AdjustmentMovementId { get; set; }
    public StocktakeSession? StocktakeSession { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }

    public decimal? Variance => CountedQuantity is null
        ? null
        : CountedQuantity.Value - ExpectedQuantity;
}
