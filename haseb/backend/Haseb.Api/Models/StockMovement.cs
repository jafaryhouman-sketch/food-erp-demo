namespace Haseb.Api.Models;

public class StockMovement
{
    public int Id { get; set; }
    public int ProductId { get; set; }
    public string Type { get; set; } = "";
    public decimal Quantity { get; set; }
    public decimal BalanceAfter { get; set; }
    public string? Description { get; set; }
    // کلید جلوگیری از ثبت دوباره؛ برای گردش‌های قدیمی و درخواست‌های بدون کلید خالی است.
    public string? IdempotencyKey { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public Product? Product { get; set; }
}
