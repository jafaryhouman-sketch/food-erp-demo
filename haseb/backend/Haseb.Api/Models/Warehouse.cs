namespace Haseb.Api.Models;

// آماده‌سازی چندشرکتی/چندشعبه‌ای طبق سند طراحی؛ در MVP یک شرکت و شعبه پیش‌فرض ساخته می‌شود.
public class Company
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public class Branch
{
    public int Id { get; set; }
    public int CompanyId { get; set; }
    public string Name { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public Company? Company { get; set; }
}

public static class WarehouseTypes
{
    public const string Main = "Main";
    public const string Quarantine = "Quarantine";
    public const string Transit = "Transit";
}

public class Warehouse
{
    public int Id { get; set; }
    public int BranchId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    // Main | Quarantine | Transit
    public string Type { get; set; } = WarehouseTypes.Main;
    public bool IsActive { get; set; } = true;
    // موجودی منفی طبق تصمیم تأییدشده بدون استثنا ممنوع است؛ این پرچم فقط جای سیاست آینده است.
    public bool AllowNegativeStock { get; set; }
    public Branch? Branch { get; set; }
}

// حداقل موجودی به تفکیک انبار و کالا.
public class WarehouseProductSetting
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    public int ProductId { get; set; }
    public decimal MinimumQuantity { get; set; }
    public Warehouse? Warehouse { get; set; }
    public Product? Product { get; set; }
}
