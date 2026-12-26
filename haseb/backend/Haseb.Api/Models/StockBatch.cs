namespace Haseb.Api.Models;

// بچ (Lot) کالا؛ به انبار وابسته نیست و یک بچ می‌تواند در چند انبار موجودی داشته باشد.
public class StockBatch
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string BatchCode { get; set; } = "";
    public DateOnly? ProductionDate { get; set; }
    public DateOnly? ExpiryDate { get; set; }
    // تأمین‌کننده‌ی بچ (فاز A خرید)؛ کلید خارجی واقعی است و تأمین‌کننده‌ی
    // دارای بچ حذف نمی‌شود.
    public int? SupplierId { get; set; }
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;
    // قلاب ارزش‌گذاری آینده (FIFO/میانگین موزون)؛ روش نهایی هنوز تصمیم‌گیری نشده است.
    public decimal? UnitCost { get; set; }
    // بچ ساخته‌شده برای موجودی و سابقه قبلی هنگام مهاجرت فاز ۱.
    public bool IsLegacy { get; set; }
    // بچ مرجوعی: وقتی بچ اصلی مرجوعی مشخص نیست، با تاریخ انقضای اعلامی ساخته
    // و علامت‌گذاری می‌شود (سند طراحی، بخش ۳).
    public bool IsReturnBatch { get; set; }
    public bool IsActive { get; set; } = true;
    public Product? Product { get; set; }
    public Supplier? Supplier { get; set; }
}

// مانده موجودی به تفکیک انبار + کالا + بچ.
// حقیقت نهایی دفتر گردش است؛ این مانده در همان تراکنش سند به‌روز و از روی دفتر قابل بازسازی است.
public class InventoryBalance
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    public int ProductId { get; set; }
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }
    public decimal ReservedQuantity { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public Warehouse? Warehouse { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
    public decimal AvailableQuantity => Quantity - ReservedQuantity;
}

// تبدیل واحد کالا (کارتن/بسته/وزن) به واحد پایه؛ مقدار ذخیره‌شده همیشه واحد پایه است.
public class ProductUnitConversion
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string UnitName { get; set; } = "";
    public decimal FactorToBase { get; set; }
    public bool IsDefaultForPurchase { get; set; }
    public bool IsDefaultForSale { get; set; }
    public Product? Product { get; set; }
}
