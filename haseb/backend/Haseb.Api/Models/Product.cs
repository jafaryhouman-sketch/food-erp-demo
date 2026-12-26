using System.ComponentModel.DataAnnotations.Schema;

namespace Haseb.Api.Models;

public class Product
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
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

    [NotMapped]
    public string BaseUnit => Unit;
}
