using System.ComponentModel.DataAnnotations.Schema;

namespace Haseb.Api.Models;

public class Product
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    // بارکد فروشگاهی برای جستجوی سریع صندوق؛ اختیاری و یکتا وقتی پر است.
    public string? Barcode { get; set; }
    public string Category { get; set; } = "";
    // واحد پایه ذخیره مقدار؛ فیلد قبلی Unit همین نقش را دارد تا داده قبلی بی‌معنا نشود.
    public string Unit { get; set; } = "عدد";
    public decimal Price { get; set; }
    public bool IsActive { get; set; } = true;
    // بچ‌محور بودن انتخابی است؛ پیش‌فرض کالای غذایی بچ‌محور و تاریخ‌دار است.
    public bool TrackBatch { get; set; } = true;
    public bool TrackExpiry { get; set; } = true;
    // عمر مفید پیش‌فرض برای پیشنهاد تاریخ انقضا هنگام رسید (فاز ۲).
    public int? ShelfLifeDays { get; set; }
    // نرخ مالیات اختصاصی کالا (درصد)؛ خالی یعنی نرخ تنظیمات Sales:TaxRatePercent.
    // کالای معاف با صفر مشخص می‌شود (سند طراحی بخش ۵، فاز C).
    public decimal? TaxRatePercent { get; set; }
    // وزن و حجم هر واحد پایه برای کنترل ظرفیت خودرو در سفر توزیع
    // (فاز B)؛ خالی یعنی نامشخص و کنترل ظرفیت فقط با داده‌ی معلوم
    // اعمال می‌شود (سند طراحی distribution-fleet-fa بخش ۲٫۱).
    public decimal? WeightKgPerUnit { get; set; }
    public decimal? VolumeM3PerUnit { get; set; }
    // نیازمند زنجیره‌ی سرد؛ بارگیری روی خودروی بدون یخچال هشدار یا
    // در حالت Block ممنوعیت می‌گیرد.
    public bool RequiresRefrigeration { get; set; }

    [NotMapped]
    public string BaseUnit => Unit;
}
