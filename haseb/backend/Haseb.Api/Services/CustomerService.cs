using Haseb.Api.Data;
using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Services;

// مشتری، لیست قیمت و مانده‌ی مشتری (فاز A چرخه‌ی مشتری و سفارش؛ سند طراحی
// docs/design/customer-order-cycle-fa.md). منطق اینجا می‌ماند تا هم
// نقطه‌های پایانی نازک بمانند و هم تست‌ها مستقیم صدا بزنند.

public enum CustomerStatus { Created, Ok, Replayed, NotFound, BadRequest, Conflict }

public record CustomerRequest(
    string? Code, string? Name, string? Type = null, string? ContactName = null,
    string? Phone = null, string? City = null, string? Address = null,
    string? TaxId = null, decimal CreditLimit = 0, int? PaymentTermsDays = null,
    int? PriceListId = null, bool IsActive = true, string? IdempotencyKey = null,
    decimal? Latitude = null, decimal? Longitude = null);

public record CustomerResult(
    CustomerStatus Status, Customer? Customer = null, string? Error = null);

// مانده‌ی مشتری همیشه محاسبه‌ای است (سند طراحی بخش ۷): فاکتورهای نهایی
// منهای بستانکاری مرجوعی‌های تأییدشده منهای دریافت‌ها. مواجهه‌ی اعتباری
// مانده + بخش فاکتورنشده‌ی سفارش‌های تأییدشده است تا هیچ مبلغی دوبار
// شمرده نشود؛ بستانکاری مصرف‌نشده پیش‌دریافت مشتری است.
public record CustomerBalance(
    int CustomerId, string CustomerCode, string CustomerName,
    decimal CreditLimit, int PaymentTermsDays,
    decimal OpenInvoiceTotal, decimal ReturnCreditTotal, decimal PaymentTotal,
    decimal Receivables, decimal Balance, decimal AvailableCredit,
    DateTime AsOfUtc, decimal ConfirmedOrderExposure = 0,
    decimal CreditExposure = 0, decimal UnappliedCredit = 0,
    decimal OverdueInvoiceTotal = 0, int OverdueInvoiceCount = 0);

public record PriceListRequest(
    string? Code, string? Name, string? Description = null,
    bool IsActive = true, bool IsDefault = false, string? IdempotencyKey = null);

public record PriceListResult(
    CustomerStatus Status, PriceList? PriceList = null, string? Error = null);

public record PriceListItemRequest(
    int ProductId, decimal UnitPrice,
    DateOnly? EffectiveFrom = null, DateOnly? EffectiveTo = null);

public record PriceListItemResult(
    CustomerStatus Status, PriceListItem? Item = null, string? Error = null);

// منبع قیمت برای عکس‌برداری در سفارش (فاز B) و نمایش به کاربر.
public static class PriceSources
{
    public const string CustomerPriceList = "CustomerPriceList";
    public const string DefaultPriceList = "DefaultPriceList";
    public const string BasePrice = "BasePrice";

    public static string Label(string source) => source switch
    {
        CustomerPriceList => "لیست قیمت مشتری",
        DefaultPriceList => "لیست قیمت پیش‌فرض",
        _ => "قیمت پایه‌ی کالا"
    };
}

public record ResolvedPrice(
    int CustomerId, int ProductId, string ProductCode, string ProductName,
    string Unit, decimal BasePrice, decimal UnitPrice, string Source,
    string SourceLabel, int? PriceListId, string? PriceListName, DateOnly Date);

public record ResolvedPriceResult(
    CustomerStatus Status, ResolvedPrice? Price = null, string? Error = null);

public static class CustomerService
{
    public const int MaxPaymentTermsDays = 365;

    private static string? Trimmed(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ValidateCustomer(CustomerRequest input, int defaultTermsDays)
    {
        var code = Trimmed(input.Code);
        var name = Trimmed(input.Name);
        if (code is null || code.Length > 50)
            return "کد مشتری الزامی است و حداکثر ۵۰ نویسه می‌تواند باشد.";
        if (name is null || name.Length > 200)
            return "نام مشتری الزامی است و حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        if (!string.IsNullOrWhiteSpace(input.Type) && !CustomerTypes.IsValid(input.Type.Trim()))
            return "نوع مشتری معتبر نیست؛ یکی از Retail (خرده‌فروش)، Wholesale (عمده‌فروش)، Distributor (پخش‌کننده) یا Other (سایر) باشد.";
        if ((Trimmed(input.ContactName)?.Length ?? 0) > 200)
            return "نام رابط مشتری حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        var phone = Trimmed(input.Phone);
        if (phone is not null && (phone.Length > 30
            || phone.Any(ch => !(char.IsDigit(ch) || ch is '+' or '-' or ' ' or '(' or ')'))))
            return "شماره تماس مشتری معتبر نیست؛ فقط رقم و نویسه‌های + - ( ) و فاصله مجاز است.";
        if ((Trimmed(input.City)?.Length ?? 0) > 100)
            return "نام شهر حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.Address)?.Length ?? 0) > 500)
            return "نشانی مشتری حداکثر ۵۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.TaxId)?.Length ?? 0) > 50)
            return "شناسه‌ی مالیاتی/اقتصادی حداکثر ۵۰ نویسه می‌تواند باشد.";
        if (input.CreditLimit < 0)
            return "سقف اعتبار مشتری نمی‌تواند منفی باشد؛ صفر یعنی فروش نقدی.";
        var terms = input.PaymentTermsDays ?? defaultTermsDays;
        if (terms is < 0 or > MaxPaymentTermsDays)
            return "مهلت پرداخت باید بین ۰ تا ۳۶۵ روز باشد.";
        if ((Trimmed(input.IdempotencyKey)?.Length ?? 0) > 100)
            return "کلید Idempotency حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        // مختصات محل مشتری (فاز A ناوگان)؛ فقط ذخیره می‌شود.
        var coordinateError = FleetService.ValidateCoordinates(
            input.Latitude, input.Longitude, "مشتری");
        if (coordinateError is not null)
            return coordinateError;
        return null;
    }

    private static async Task<Customer?> LoadAsync(
        HasebDbContext db, int id, CancellationToken ct) =>
        await db.Customers.Include(c => c.PriceList).Include(c => c.Route)
            .SingleOrDefaultAsync(c => c.Id == id, ct);

    public static async Task<CustomerResult> CreateAsync(
        HasebDbContext db, CustomerRequest input, int defaultTermsDays = 30,
        CancellationToken ct = default)
    {
        var error = ValidateCustomer(input, defaultTermsDays);
        if (error is not null)
            return new CustomerResult(CustomerStatus.BadRequest, Error: error);

        var idempotencyKey = Trimmed(input.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            var existing = await db.Customers.Include(c => c.PriceList)
                .SingleOrDefaultAsync(c => c.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
                return new CustomerResult(CustomerStatus.Replayed, existing);
        }

        var main = await InventoryService.EnsureDefaultWarehouseAsync(db, ct);
        var code = input.Code!.Trim();
        if (await db.Customers.AnyAsync(
                c => c.BranchId == main.BranchId && c.Code == code, ct))
            return new CustomerResult(CustomerStatus.Conflict,
                Error: "کد مشتری در این شعبه تکراری است.");

        if (input.PriceListId is not null)
        {
            var list = await db.PriceLists.AsNoTracking()
                .SingleOrDefaultAsync(l => l.Id == input.PriceListId, ct);
            if (list is null)
                return new CustomerResult(CustomerStatus.BadRequest,
                    Error: "لیست قیمت انتخاب‌شده پیدا نشد.");
            if (!list.IsActive)
                return new CustomerResult(CustomerStatus.BadRequest,
                    Error: "لیست قیمت انتخاب‌شده غیرفعال است و به مشتری منتسب نمی‌شود.");
        }

        var now = DateTime.UtcNow;
        var customer = new Customer
        {
            BranchId = main.BranchId,
            Code = code,
            Name = input.Name!.Trim(),
            Type = Trimmed(input.Type) ?? CustomerTypes.Retail,
            ContactName = Trimmed(input.ContactName),
            Phone = Trimmed(input.Phone),
            City = Trimmed(input.City),
            Address = Trimmed(input.Address),
            TaxId = Trimmed(input.TaxId),
            CreditLimit = input.CreditLimit,
            PaymentTermsDays = input.PaymentTermsDays ?? defaultTermsDays,
            PriceListId = input.PriceListId,
            IsActive = input.IsActive,
            Latitude = input.Latitude,
            Longitude = input.Longitude,
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey
        };
        db.Customers.Add(customer);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // مسابقه‌ی هم‌زمانی روی کد یکتا یا کلید Idempotency.
            db.ChangeTracker.Clear();
            if (idempotencyKey is not null)
            {
                var replay = await db.Customers.Include(c => c.PriceList)
                    .SingleOrDefaultAsync(c => c.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return new CustomerResult(CustomerStatus.Replayed, replay);
            }
            return new CustomerResult(CustomerStatus.Conflict,
                Error: "کد مشتری در این شعبه تکراری است.");
        }
        return new CustomerResult(CustomerStatus.Created, await LoadAsync(db, customer.Id, ct));
    }

    public static async Task<CustomerResult> UpdateAsync(
        HasebDbContext db, int id, CustomerRequest input, int defaultTermsDays = 30,
        CancellationToken ct = default)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
            return new CustomerResult(CustomerStatus.NotFound, Error: "مشتری پیدا نشد.");
        var error = ValidateCustomer(input, defaultTermsDays);
        if (error is not null)
            return new CustomerResult(CustomerStatus.BadRequest, Error: error);

        var code = input.Code!.Trim();
        if (await db.Customers.AnyAsync(
                c => c.BranchId == customer.BranchId && c.Code == code && c.Id != id, ct))
            return new CustomerResult(CustomerStatus.Conflict,
                Error: "کد مشتری در این شعبه تکراری است.");

        // انتساب تازه به لیست غیرفعال ممنوع است؛ ولی اگر لیست منتسب قبلی
        // بعداً غیرفعال شده، ویرایش بقیه‌ی مشتری نباید گیر کند (قیمت در آن
        // حالت از لیست پیش‌فرض/قیمت پایه می‌آید).
        if (input.PriceListId is not null && input.PriceListId != customer.PriceListId)
        {
            var list = await db.PriceLists.AsNoTracking()
                .SingleOrDefaultAsync(l => l.Id == input.PriceListId, ct);
            if (list is null)
                return new CustomerResult(CustomerStatus.BadRequest,
                    Error: "لیست قیمت انتخاب‌شده پیدا نشد.");
            if (!list.IsActive)
                return new CustomerResult(CustomerStatus.BadRequest,
                    Error: "لیست قیمت انتخاب‌شده غیرفعال است و به مشتری منتسب نمی‌شود.");
        }
        else if (input.PriceListId is not null
            && !await db.PriceLists.AnyAsync(l => l.Id == input.PriceListId, ct))
        {
            return new CustomerResult(CustomerStatus.BadRequest,
                Error: "لیست قیمت انتخاب‌شده پیدا نشد.");
        }

        customer.Code = code;
        customer.Name = input.Name!.Trim();
        customer.Type = Trimmed(input.Type) ?? customer.Type;
        customer.ContactName = Trimmed(input.ContactName);
        customer.Phone = Trimmed(input.Phone);
        customer.City = Trimmed(input.City);
        customer.Address = Trimmed(input.Address);
        customer.TaxId = Trimmed(input.TaxId);
        customer.CreditLimit = input.CreditLimit;
        customer.PaymentTermsDays = input.PaymentTermsDays ?? customer.PaymentTermsDays;
        customer.PriceListId = input.PriceListId;
        customer.IsActive = input.IsActive;
        customer.Latitude = input.Latitude;
        customer.Longitude = input.Longitude;
        customer.UpdatedAt = DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new CustomerResult(CustomerStatus.Conflict,
                Error: "کد مشتری در این شعبه تکراری است.");
        }
        return new CustomerResult(CustomerStatus.Ok, await LoadAsync(db, id, ct));
    }

    public static async Task<CustomerResult> SetActiveAsync(
        HasebDbContext db, int id, bool isActive, CancellationToken ct = default)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
            return new CustomerResult(CustomerStatus.NotFound, Error: "مشتری پیدا نشد.");
        customer.IsActive = isActive;
        customer.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return new CustomerResult(CustomerStatus.Ok, await LoadAsync(db, id, ct));
    }

    // مشتری دارای سابقه‌ی سفارش (فاز B؛ فاکتور/دریافت در فاز C) حذف فیزیکی
    // نمی‌شود و باید غیرفعال شود تا تاریخچه‌ی فروش حفظ شود.
    public static async Task<CustomerResult> DeleteAsync(
        HasebDbContext db, int id, CancellationToken ct = default)
    {
        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (customer is null)
            return new CustomerResult(CustomerStatus.NotFound, Error: "مشتری پیدا نشد.");
        if (await db.Users.AnyAsync(u => u.CustomerId == id, ct))
            return new CustomerResult(CustomerStatus.Conflict,
                Error: "این مشتری حساب کاربری درگاه دارد و قابل حذف نیست؛ اول اتصال حساب درگاه را در مدیریت کاربران قطع کنید.");
        if (await db.SalesOrders.AnyAsync(o => o.CustomerId == id, ct)
            || await db.SalesInvoices.AnyAsync(i => i.CustomerId == id, ct)
            || await db.CustomerPayments.AnyAsync(p => p.CustomerId == id, ct)
            || await db.SalesReturns.AnyAsync(r => r.CustomerId == id, ct))
            return new CustomerResult(CustomerStatus.Conflict,
                Error: "این مشتری سابقه‌ی سفارش/فاکتور/دریافت دارد و قابل حذف نیست؛ به‌جای حذف، مشتری را غیرفعال کنید.");
        db.Customers.Remove(customer);
        await db.SaveChangesAsync(ct);
        return new CustomerResult(CustomerStatus.Ok);
    }

    public static async Task<CustomerBalance?> GetBalanceAsync(
        HasebDbContext db, int customerId, CancellationToken ct = default)
    {
        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return null;
        var financials = await FulfillmentService.ComputeFinancialsAsync(
            db, customerId, ct);
        return new CustomerBalance(
            customer.Id, customer.Code, customer.Name,
            customer.CreditLimit, customer.PaymentTermsDays,
            financials.InvoiceTotal, financials.ReturnCreditTotal,
            financials.PaymentTotal,
            financials.Balance, financials.Balance,
            customer.CreditLimit - financials.CreditExposure,
            DateTime.UtcNow, financials.UninvoicedExposure,
            financials.CreditExposure, financials.UnappliedCredit,
            financials.OverdueTotal, financials.OverdueCount);
    }

    // ---- لیست قیمت ----

    private static string? ValidatePriceList(PriceListRequest input)
    {
        var code = Trimmed(input.Code);
        var name = Trimmed(input.Name);
        if (code is null || code.Length > 50)
            return "کد لیست قیمت الزامی است و حداکثر ۵۰ نویسه می‌تواند باشد.";
        if (name is null || name.Length > 200)
            return "نام لیست قیمت الزامی است و حداکثر ۲۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.Description)?.Length ?? 0) > 500)
            return "توضیح لیست قیمت حداکثر ۵۰۰ نویسه می‌تواند باشد.";
        if ((Trimmed(input.IdempotencyKey)?.Length ?? 0) > 100)
            return "کلید Idempotency حداکثر ۱۰۰ نویسه می‌تواند باشد.";
        return null;
    }

    // حداکثر یک لیست پیش‌فرض فعال؛ پیش‌فرض تازه، قبلی را کنار می‌زند.
    // اول قبلی‌ها ذخیره می‌شوند تا شاخص یکتای فیلتردار در میانه‌ی کار نشکند.
    private static async Task ClearOtherDefaultsAsync(
        HasebDbContext db, int exceptId, CancellationToken ct)
    {
        var others = await db.PriceLists
            .Where(l => l.IsDefault && l.IsActive && l.Id != exceptId)
            .ToListAsync(ct);
        if (others.Count == 0)
            return;
        foreach (var other in others)
        {
            other.IsDefault = false;
            other.UpdatedAt = DateTime.UtcNow;
        }
        await db.SaveChangesAsync(ct);
    }

    public static async Task<PriceListResult> CreatePriceListAsync(
        HasebDbContext db, PriceListRequest input, CancellationToken ct = default)
    {
        var error = ValidatePriceList(input);
        if (error is not null)
            return new PriceListResult(CustomerStatus.BadRequest, Error: error);

        var idempotencyKey = Trimmed(input.IdempotencyKey);
        if (idempotencyKey is not null)
        {
            var existing = await db.PriceLists.AsNoTracking()
                .SingleOrDefaultAsync(l => l.IdempotencyKey == idempotencyKey, ct);
            if (existing is not null)
                return new PriceListResult(CustomerStatus.Replayed, existing);
        }

        var code = input.Code!.Trim();
        if (await db.PriceLists.AnyAsync(l => l.Code == code, ct))
            return new PriceListResult(CustomerStatus.Conflict,
                Error: "کد لیست قیمت تکراری است.");

        if (input.IsActive && input.IsDefault)
            await ClearOtherDefaultsAsync(db, exceptId: 0, ct);

        var now = DateTime.UtcNow;
        var list = new PriceList
        {
            Code = code,
            Name = input.Name!.Trim(),
            Description = Trimmed(input.Description),
            IsActive = input.IsActive,
            IsDefault = input.IsDefault,
            CreatedAt = now,
            UpdatedAt = now,
            IdempotencyKey = idempotencyKey
        };
        db.PriceLists.Add(list);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (idempotencyKey is not null)
            {
                var replay = await db.PriceLists.AsNoTracking()
                    .SingleOrDefaultAsync(l => l.IdempotencyKey == idempotencyKey, ct);
                if (replay is not null)
                    return new PriceListResult(CustomerStatus.Replayed, replay);
            }
            return new PriceListResult(CustomerStatus.Conflict,
                Error: "کد لیست قیمت تکراری است.");
        }
        return new PriceListResult(CustomerStatus.Created, list);
    }

    public static async Task<PriceListResult> UpdatePriceListAsync(
        HasebDbContext db, int id, PriceListRequest input, CancellationToken ct = default)
    {
        var list = await db.PriceLists.SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null)
            return new PriceListResult(CustomerStatus.NotFound, Error: "لیست قیمت پیدا نشد.");
        var error = ValidatePriceList(input);
        if (error is not null)
            return new PriceListResult(CustomerStatus.BadRequest, Error: error);

        var code = input.Code!.Trim();
        if (await db.PriceLists.AnyAsync(l => l.Code == code && l.Id != id, ct))
            return new PriceListResult(CustomerStatus.Conflict,
                Error: "کد لیست قیمت تکراری است.");

        if (input.IsActive && input.IsDefault)
            await ClearOtherDefaultsAsync(db, exceptId: id, ct);

        list.Code = code;
        list.Name = input.Name!.Trim();
        list.Description = Trimmed(input.Description);
        list.IsActive = input.IsActive;
        list.IsDefault = input.IsDefault;
        list.UpdatedAt = DateTime.UtcNow;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return new PriceListResult(CustomerStatus.Conflict,
                Error: "کد لیست قیمت تکراری است یا لیست پیش‌فرض فعال دیگری وجود دارد.");
        }
        return new PriceListResult(CustomerStatus.Ok, list);
    }

    // لیست قیمت دارای مشتری منتسب حذف نمی‌شود (۴۰۹)؛ غیرفعالش کنید یا اول
    // انتساب مشتری‌ها را بردارید. ردیف‌های قیمت همراه لیست حذف می‌شوند چون
    // قیمت سفارش‌ها عکس‌برداری می‌شود و به ردیف ارجاع ندارد.
    public static async Task<PriceListResult> DeletePriceListAsync(
        HasebDbContext db, int id, CancellationToken ct = default)
    {
        var list = await db.PriceLists.SingleOrDefaultAsync(l => l.Id == id, ct);
        if (list is null)
            return new PriceListResult(CustomerStatus.NotFound, Error: "لیست قیمت پیدا نشد.");
        if (await db.Customers.AnyAsync(c => c.PriceListId == id, ct))
            return new PriceListResult(CustomerStatus.Conflict,
                Error: "این لیست قیمت به مشتری منتسب است و قابل حذف نیست؛ به‌جای حذف، آن را غیرفعال کنید یا انتساب مشتری‌ها را بردارید.");
        db.PriceLists.Remove(list);
        await db.SaveChangesAsync(ct);
        return new PriceListResult(CustomerStatus.Ok);
    }

    private static bool Overlaps(
        DateOnly? fromA, DateOnly? toA, DateOnly? fromB, DateOnly? toB) =>
        (fromA is null || toB is null || fromA <= toB)
        && (fromB is null || toA is null || fromB <= toA);

    private static async Task<(CustomerStatus Status, string Error)?> ValidateItemAsync(
        HasebDbContext db, int priceListId, PriceListItemRequest input,
        int? exceptItemId, CancellationToken ct)
    {
        if (input.UnitPrice < 0)
            return (CustomerStatus.BadRequest, "قیمت واحد نمی‌تواند منفی باشد.");
        if (input.EffectiveFrom is not null && input.EffectiveTo is not null
            && input.EffectiveFrom > input.EffectiveTo)
            return (CustomerStatus.BadRequest,
                "تاریخ شروع اثر قیمت نمی‌تواند بعد از تاریخ پایان آن باشد.");
        if (!await db.Products.AnyAsync(p => p.Id == input.ProductId, ct))
            return (CustomerStatus.NotFound, "کالای ردیف قیمت پیدا نشد.");
        var siblings = await db.PriceListItems.AsNoTracking()
            .Where(i => i.PriceListId == priceListId && i.ProductId == input.ProductId
                && (exceptItemId == null || i.Id != exceptItemId))
            .ToListAsync(ct);
        if (siblings.Any(i => Overlaps(
                i.EffectiveFrom, i.EffectiveTo, input.EffectiveFrom, input.EffectiveTo)))
            return (CustomerStatus.Conflict,
                "برای این کالا در این لیست قیمت، ردیف دیگری با بازه‌ی اثر هم‌پوشان وجود دارد؛ بازه‌ها را اصلاح کنید.");
        return null;
    }

    public static async Task<PriceListItemResult> CreateItemAsync(
        HasebDbContext db, int priceListId, PriceListItemRequest input,
        CancellationToken ct = default)
    {
        if (!await db.PriceLists.AnyAsync(l => l.Id == priceListId, ct))
            return new PriceListItemResult(CustomerStatus.NotFound,
                Error: "لیست قیمت پیدا نشد.");
        var error = await ValidateItemAsync(db, priceListId, input, null, ct);
        if (error is not null)
            return new PriceListItemResult(error.Value.Status, Error: error.Value.Error);
        var now = DateTime.UtcNow;
        var item = new PriceListItem
        {
            PriceListId = priceListId,
            ProductId = input.ProductId,
            UnitPrice = input.UnitPrice,
            EffectiveFrom = input.EffectiveFrom,
            EffectiveTo = input.EffectiveTo,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.PriceListItems.Add(item);
        await db.SaveChangesAsync(ct);
        // بارگذاری tracked تا اگر کالا از قبل در همین DbContext ردیابی
        // می‌شود همان نمونه برگردد؛ نمونه‌ی AsNoTracking روی ردیف tracked
        // بنشیند، EF نمونه‌ی دوم همان کلید را رد می‌کند.
        item.Product = await db.Products
            .SingleOrDefaultAsync(p => p.Id == item.ProductId, ct);
        return new PriceListItemResult(CustomerStatus.Created, item);
    }

    public static async Task<PriceListItemResult> UpdateItemAsync(
        HasebDbContext db, int priceListId, int itemId, PriceListItemRequest input,
        CancellationToken ct = default)
    {
        var item = await db.PriceListItems.SingleOrDefaultAsync(
            i => i.Id == itemId && i.PriceListId == priceListId, ct);
        if (item is null)
            return new PriceListItemResult(CustomerStatus.NotFound,
                Error: "ردیف قیمت پیدا نشد.");
        var error = await ValidateItemAsync(db, priceListId, input, itemId, ct);
        if (error is not null)
            return new PriceListItemResult(error.Value.Status, Error: error.Value.Error);
        item.ProductId = input.ProductId;
        item.UnitPrice = input.UnitPrice;
        item.EffectiveFrom = input.EffectiveFrom;
        item.EffectiveTo = input.EffectiveTo;
        item.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        // بارگذاری tracked تا اگر کالا از قبل در همین DbContext ردیابی
        // می‌شود همان نمونه برگردد؛ نمونه‌ی AsNoTracking روی ردیف tracked
        // بنشیند، EF نمونه‌ی دوم همان کلید را رد می‌کند.
        item.Product = await db.Products
            .SingleOrDefaultAsync(p => p.Id == item.ProductId, ct);
        return new PriceListItemResult(CustomerStatus.Ok, item);
    }

    public static async Task<PriceListItemResult> DeleteItemAsync(
        HasebDbContext db, int priceListId, int itemId, CancellationToken ct = default)
    {
        var item = await db.PriceListItems.SingleOrDefaultAsync(
            i => i.Id == itemId && i.PriceListId == priceListId, ct);
        if (item is null)
            return new PriceListItemResult(CustomerStatus.NotFound,
                Error: "ردیف قیمت پیدا نشد.");
        db.PriceListItems.Remove(item);
        await db.SaveChangesAsync(ct);
        return new PriceListItemResult(CustomerStatus.Ok);
    }

    // تعیین قیمت سه‌لایه (سند طراحی بخش ۲): لیست فعال مشتری، لیست پیش‌فرض
    // فعال، قیمت پایه‌ی کالا. ردیف مؤثر در تاریخ داده‌شده (پیش‌فرض امروز UTC).
    public static async Task<ResolvedPriceResult> ResolvePriceAsync(
        HasebDbContext db, int customerId, int productId, DateOnly? date = null,
        CancellationToken ct = default)
    {
        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == customerId, ct);
        if (customer is null)
            return new ResolvedPriceResult(CustomerStatus.NotFound, Error: "مشتری پیدا نشد.");
        var product = await db.Products.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == productId, ct);
        if (product is null)
            return new ResolvedPriceResult(CustomerStatus.NotFound, Error: "کالا پیدا نشد.");

        var onDate = date ?? DateOnly.FromDateTime(DateTime.UtcNow);

        async Task<(PriceList List, PriceListItem Item)?> FindInListAsync(int? listId)
        {
            if (listId is null)
                return null;
            var list = await db.PriceLists.AsNoTracking()
                .SingleOrDefaultAsync(l => l.Id == listId && l.IsActive, ct);
            if (list is null)
                return null;
            var item = (await db.PriceListItems.AsNoTracking()
                    .Where(i => i.PriceListId == list.Id && i.ProductId == productId)
                    .ToListAsync(ct))
                .Where(i => (i.EffectiveFrom is null || i.EffectiveFrom <= onDate)
                    && (i.EffectiveTo is null || i.EffectiveTo >= onDate))
                .OrderByDescending(i => i.EffectiveFrom ?? DateOnly.MinValue)
                .ThenByDescending(i => i.Id)
                .FirstOrDefault();
            return item is null ? null : (list, item);
        }

        var fromCustomer = await FindInListAsync(customer.PriceListId);
        if (fromCustomer is not null)
            return new ResolvedPriceResult(CustomerStatus.Ok, new ResolvedPrice(
                customer.Id, product.Id, product.Code, product.Name, product.Unit,
                product.Price, fromCustomer.Value.Item.UnitPrice,
                PriceSources.CustomerPriceList,
                PriceSources.Label(PriceSources.CustomerPriceList),
                fromCustomer.Value.List.Id, fromCustomer.Value.List.Name, onDate));

        var defaultListId = await db.PriceLists.AsNoTracking()
            .Where(l => l.IsActive && l.IsDefault)
            .Select(l => (int?)l.Id)
            .FirstOrDefaultAsync(ct);
        var fromDefault = defaultListId == customer.PriceListId
            ? null
            : await FindInListAsync(defaultListId);
        if (fromDefault is not null)
            return new ResolvedPriceResult(CustomerStatus.Ok, new ResolvedPrice(
                customer.Id, product.Id, product.Code, product.Name, product.Unit,
                product.Price, fromDefault.Value.Item.UnitPrice,
                PriceSources.DefaultPriceList,
                PriceSources.Label(PriceSources.DefaultPriceList),
                fromDefault.Value.List.Id, fromDefault.Value.List.Name, onDate));

        return new ResolvedPriceResult(CustomerStatus.Ok, new ResolvedPrice(
            customer.Id, product.Id, product.Code, product.Name, product.Unit,
            product.Price, product.Price,
            PriceSources.BasePrice, PriceSources.Label(PriceSources.BasePrice),
            null, null, onDate));
    }
}
