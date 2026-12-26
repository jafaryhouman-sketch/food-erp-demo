namespace Haseb.Api.Models;

// بستن سفر و تسویه (فاز C توزیع؛ سند طراحی
// docs/design/distribution-fleet-fa.md بخش‌های ۵ و ۶). سفر تکمیل‌شده
// (Completed) هنوز از نظر مالی/موجودی باز است: کالای باقی‌مانده روی
// خودرو و وصول تحویل‌نشده‌ی راننده باید با سند تعیین‌تکلیف شود تا سفر
// «بسته» (Closed) شود. هیچ مانده‌ای مستقیم ویرایش نمی‌شود: برگشت کالا
// گردش انتقال جفت (خروج از خودرو + ورود به مقصد) می‌سازد، کسری گردش
// تعدیل خروجی با دلیل و تأیید، و تحویل وجه ردیف دفتر خزانه با مبدأ همان
// سند دریافت مشتری (مانده‌ی مشتری در وصول کم شده و دوباره کم نمی‌شود).

public static class TripStockDispositionTypes
{
    // برگشت کالای باقی‌مانده‌ی خودرو به انبار اصلی یا قرنطینه.
    public const string VehicleReturn = "VehicleReturn";
    // کسری موجودی خودرو با دلیل و تأیید دارنده‌ی دسترسی جدا.
    public const string Shortage = "Shortage";

    public static string Label(string value) => value switch
    {
        Shortage => "کسری موجودی خودرو",
        _ => "برگشت موجودی خودرو به انبار"
    };
}

public static class TripStockDestinations
{
    public const string Main = "Main";
    public const string Quarantine = "Quarantine";
    // مقصد کسری: کالا از موجودی خودرو خارج و ضایعات/کسری ثبت می‌شود.
    public const string Shortage = "Shortage";

    public static string Label(string value) => value switch
    {
        Quarantine => "قرنطینه",
        Shortage => "کسری/ضایعات",
        _ => "انبار اصلی"
    };
}

// سند تعیین‌تکلیف موجودی خودرو در بستن سفر: برگشت به انبار یا کسری.
// هر ردیف به گردش‌های دفتر موجودی ارجاع می‌گیرد و سند نهایی ویرایش یا
// حذف نمی‌شود.
public class TripStockDisposition
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند؛ پس از ساخت از شناسه ساخته می‌شود (VRT-000001
    // برای برگشت، SHT-000001 برای کسری).
    public string DocumentNumber { get; set; } = "";
    public int DistributionTripId { get; set; }
    // VehicleReturn | Shortage
    public string Type { get; set; } = TripStockDispositionTypes.VehicleReturn;
    // دلیل کسری الزامی است؛ برای برگشت اختیاری.
    public string? Reason { get; set; }
    // تأییدکننده‌ی کسری از توکن می‌آید (دسترسی
    // distribution.shortages.approve)؛ برای برگشت خالی است.
    public int? ApprovedByUserId { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public DistributionTrip? DistributionTrip { get; set; }
    public List<TripStockDispositionLine> Lines { get; set; } = new();
}

public class TripStockDispositionLine
{
    public int Id { get; set; }
    public int TripStockDispositionId { get; set; }
    public int ProductId { get; set; }
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }
    // Main | Quarantine | Shortage
    public string Destination { get; set; } = TripStockDestinations.Main;
    // انبار مقصد برگشت؛ برای کسری خالی است.
    public int? DestinationWarehouseId { get; set; }
    // گردش خروج از انبار خودرو و گردش ورود به مقصد (کسری فقط خروج دارد).
    public int? OutMovementId { get; set; }
    public int? InMovementId { get; set; }

    public TripStockDisposition? TripStockDisposition { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
    public Warehouse? DestinationWarehouse { get; set; }
}

// سند تحویل وجه راننده به خزانه: وصول‌های نقد/کارت سفر با ردیف دفتر
// خزانه (مبدأ همان CustomerPayment) وارد حساب می‌شوند و چک‌ها تحویل
// مالی می‌شوند تا چرخه‌ی چک موجود ادامه یابد (ردیف دفتر چک فقط هنگام
// وصول). اختلاف وجه (تحویل کمتر از وصول) فقط با دلیل ثبت می‌شود و سند
// هزینه‌ی «کسری تحویل وجه راننده» می‌سازد تا مانده‌ی خزانه با وجه واقعی
// تحویل‌شده آشتی کند؛ تحویل بیشتر از وصول رد می‌شود.
public class DriverHandover
{
    public int Id { get; set; }
    // شماره‌ی یکتای سند (HND-000001).
    public string HandoverNumber { get; set; } = "";
    public int DistributionTripId { get; set; }
    public int DriverId { get; set; }
    // حساب خزانه‌ی تحویل نقد/کارت؛ اگر تحویل فقط چک باشد خالی می‌ماند.
    public int? TreasuryAccountId { get; set; }
    // جمع وصول نقد/کارت تحویل‌شده (مبلغ مورد انتظار) و مبلغ واقعی
    // تحویل‌شده؛ اختلاف = مورد انتظار - واقعی (کسری، نامنفی).
    public decimal ExpectedCashCardAmount { get; set; }
    public decimal ActualAmount { get; set; }
    public decimal VarianceAmount { get; set; }
    public string? VarianceReason { get; set; }
    // جمع چک‌های تحویل‌شده به مالی در همین سند.
    public decimal ChequeAmount { get; set; }
    // سند هزینه‌ی کسری وجه (اگر اختلاف باشد).
    public int? VarianceExpenseDocumentId { get; set; }
    public string? Notes { get; set; }
    public int? CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? IdempotencyKey { get; set; }

    public DistributionTrip? DistributionTrip { get; set; }
    public Driver? Driver { get; set; }
    public TreasuryAccount? TreasuryAccount { get; set; }
    public List<DriverHandoverLine> Lines { get; set; } = new();
}

public class DriverHandoverLine
{
    public int Id { get; set; }
    public int DriverHandoverId { get; set; }
    // هر وصول راننده دقیقاً در یک سند تحویل می‌آید (شاخص یکتا).
    public int DriverCollectionId { get; set; }
    public decimal Amount { get; set; }
    // Cash | Card | Cheque (عکس‌برداری از وصول)
    public string Method { get; set; } = PaymentMethods.Cash;
    // ردیف دفتر خزانه‌ی نقد/کارت؛ برای چک خالی است (وصول چک سند جدا دارد).
    public int? FinancialEntryId { get; set; }

    public DriverHandover? DriverHandover { get; set; }
    public DriverCollection? DriverCollection { get; set; }
}
