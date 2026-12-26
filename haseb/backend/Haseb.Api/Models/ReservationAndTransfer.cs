namespace Haseb.Api.Models;

// ساختار رزرو و انتقال در فاز ۱ ساخته شد؛ منطق رزرو در فاز ۳ و انتقال در فاز ۴ است.
// وضعیت رسید جزئی در فاز ۴ اضافه شد تا انتقال نیمه‌دریافت‌شده از انتقال در راه
// کامل جدا دیده شود (سند طراحی رسید جزئی را می‌خواهد).
public static class ReservationStatuses
{
    public const string Active = "Active";
    public const string PartiallyConsumed = "PartiallyConsumed";
    public const string Consumed = "Consumed";
    public const string Released = "Released";
    public const string Expired = "Expired";
}

public class StockReservation
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    // ارجاع به سند مرجع آینده (سفارش)؛ فعلاً جای‌نگهدارنده است.
    public string? ReferenceType { get; set; }
    public long? ReferenceId { get; set; }
    public string Status { get; set; } = ReservationStatuses.Active;
    public DateTime ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public int? CreatedByUserId { get; set; }
    public string? IdempotencyKey { get; set; }
    public Warehouse? Warehouse { get; set; }
    public List<ReservationAllocation> Allocations { get; set; } = new();
}

public class ReservationAllocation
{
    public int Id { get; set; }
    public int StockReservationId { get; set; }
    public int ProductId { get; set; }
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }
    public decimal ConsumedQuantity { get; set; }
    public decimal ReleasedQuantity { get; set; }
    public StockReservation? StockReservation { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
}

// ثبت عملیات مصرف/آزادسازی رزرو برای ضد تکرار: تکرار درخواست با همان کلید،
// عملیات قبلی را برمی‌گرداند و موجودی را دوباره تغییر نمی‌دهد (سند طراحی، بخش ۴).
public class ReservationOperation
{
    public int Id { get; set; }
    public int StockReservationId { get; set; }
    // Consume | Release
    public string OperationType { get; set; } = "";
    public int? ProductId { get; set; }
    public decimal Quantity { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public StockReservation? StockReservation { get; set; }
}

public static class TransferStatuses
{
    public const string Draft = "Draft";
    public const string InTransit = "InTransit";
    public const string PartiallyReceived = "PartiallyReceived";
    public const string Received = "Received";
    public const string Cancelled = "Cancelled";
}

public class StockTransfer
{
    public int Id { get; set; }
    public int FromWarehouseId { get; set; }
    public int ToWarehouseId { get; set; }
    // انبار در راهی که هنگام ارسال استفاده شد؛ تا رسید/لغو، موجودی آنجاست.
    public int? TransitWarehouseId { get; set; }
    public string Status { get; set; } = TransferStatuses.Draft;
    // دلیل انتقال؛ وقتی مقصد قرنطینه است الزامی است (سند طراحی، بخش ۳).
    public string? Reason { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ShippedAt { get; set; }
    public DateTime? ReceivedAt { get; set; }
    public DateTime? CancelledAt { get; set; }
    public string? IdempotencyKey { get; set; }
    public Warehouse? FromWarehouse { get; set; }
    public Warehouse? ToWarehouse { get; set; }
    public Warehouse? TransitWarehouse { get; set; }
    public List<StockTransferLine> Lines { get; set; } = new();
}

public class StockTransferLine
{
    public int Id { get; set; }
    public int StockTransferId { get; set; }
    public int ProductId { get; set; }
    public int StockBatchId { get; set; }
    public decimal Quantity { get; set; }
    public decimal ReceivedQuantity { get; set; }
    // کسری انتقال با سند تعدیل جدا ثبت می‌شود و اینجا جمع آن نگه داشته می‌شود.
    public decimal ShortageQuantity { get; set; }
    public StockTransfer? StockTransfer { get; set; }
    public Product? Product { get; set; }
    public StockBatch? StockBatch { get; set; }
}

// ثبت عملیات ارسال/رسید/لغو انتقال برای ضد تکرار: تکرار درخواست با همان کلید،
// عملیات قبلی را برمی‌گرداند و موجودی را دوباره جابه‌جا نمی‌کند (سند طراحی، بخش ۴).
public class TransferOperation
{
    public int Id { get; set; }
    public int StockTransferId { get; set; }
    // Ship | Receive | Cancel
    public string OperationType { get; set; } = "";
    public decimal Quantity { get; set; }
    public string IdempotencyKey { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public StockTransfer? StockTransfer { get; set; }
}
