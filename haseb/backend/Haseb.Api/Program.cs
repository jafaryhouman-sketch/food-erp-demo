using Haseb.Api.Data;
using Haseb.Api.Models;
using Haseb.Api.Services;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// رمز دیتابیس هیچ مقدار پیش‌فرضی ندارد؛ بدون تنظیمات، برنامه با خطای روشن متوقف می‌شود.
var connectionString = builder.Configuration.GetConnectionString("Default");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException(
        "رشته اتصال دیتابیس تنظیم نشده است. متغیر ConnectionStrings__Default را تنظیم کنید " +
        "(در Docker Compose از فایل haseb/.env و متغیر POSTGRES_PASSWORD خوانده می‌شود).");

builder.Services.AddDbContext<HasebDbContext>(options =>
    options.UseNpgsql(connectionString));

var app = builder.Build();

// Swagger فقط در محیط توسعه باز است، نه در Production.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HasebDbContext>();
    // ساختار دیتابیس فقط با Migrationهای EF Core مدیریت می‌شود.
    // Migration اولیه به‌صورت idempotent نوشته شده تا روی دیتابیس قبلی
    // (ساخته‌شده با EnsureCreated و بدون جدول تاریخچه Migration) هم بدون حذف داده اجرا شود.
    await db.Database.MigrateAsync();
}

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "haseb-api" }));
app.MapGet("/api/v1", () => Results.Ok(new { name = "حاسب", version = "0.2", modules = new[] { "products", "inventory" } }));

// کالاها
app.MapGet("/api/v1/products", async (HasebDbContext db) =>
    Results.Ok(await db.Products.AsNoTracking().OrderBy(p => p.Id).ToListAsync()));

app.MapGet("/api/v1/products/{id:int}", async (int id, HasebDbContext db) =>
{
    var product = await db.Products.FindAsync(id);
    return product is null ? Results.NotFound() : Results.Ok(product);
});

app.MapPost("/api/v1/products", async (ProductInput input, HasebDbContext db) =>
{
    if (string.IsNullOrWhiteSpace(input.Code) || string.IsNullOrWhiteSpace(input.Name) || input.Price < 0
        || input.Code.Trim().Length > 50 || input.Name.Trim().Length > 200
        || (input.Category?.Length ?? 0) > 100 || (input.Unit?.Length ?? 0) > 30)
        return Results.BadRequest(new { error = "کد، نام، گروه، واحد یا قیمت کالا معتبر نیست؛ طول فیلدها را بررسی کنید." });

    var normalizedCode = input.Code.Trim();
    if (await db.Products.AnyAsync(p => p.Code == normalizedCode))
        return Results.Conflict(new { error = "کد کالا تکراری است." });

    var product = new Product
    {
        Code = input.Code.Trim(),
        Name = input.Name.Trim(),
        Category = input.Category ?? "",
        Unit = input.Unit ?? "عدد",
        Price = input.Price,
        IsActive = input.IsActive,
        TrackBatch = input.TrackBatch,
        TrackExpiry = input.TrackBatch && input.TrackExpiry,
        ShelfLifeDays = input.ShelfLifeDays
    };

    db.Products.Add(product);
    await db.SaveChangesAsync();
    return Results.Created($"/api/v1/products/{product.Id}", product);
});

app.MapPut("/api/v1/products/{id:int}", async (int id, ProductInput input, HasebDbContext db) =>
{
    var product = await db.Products.FindAsync(id);
    if (product is null) return Results.NotFound();
    if (string.IsNullOrWhiteSpace(input.Code) || string.IsNullOrWhiteSpace(input.Name) || input.Price < 0
        || input.Code.Trim().Length > 50 || input.Name.Trim().Length > 200
        || (input.Category?.Length ?? 0) > 100 || (input.Unit?.Length ?? 0) > 30)
        return Results.BadRequest(new { error = "اطلاعات کالا معتبر نیست؛ طول کد، نام، گروه و واحد را بررسی کنید." });

    var normalizedCode = input.Code.Trim();
    if (await db.Products.AnyAsync(p => p.Code == normalizedCode && p.Id != id))
        return Results.Conflict(new { error = "کد کالا تکراری است." });

    product.Code = input.Code.Trim();
    product.Name = input.Name.Trim();
    product.Category = input.Category ?? "";
    product.Unit = input.Unit ?? "عدد";
    product.Price = input.Price;
    product.IsActive = input.IsActive;
    product.TrackBatch = input.TrackBatch;
    product.TrackExpiry = input.TrackBatch && input.TrackExpiry;
    product.ShelfLifeDays = input.ShelfLifeDays;
    await db.SaveChangesAsync();
    return Results.Ok(product);
});

app.MapDelete("/api/v1/products/{id:int}", async (int id, HasebDbContext db) =>
{
    var status = await InventoryService.DeleteProductAsync(db, id);
    return status switch
    {
        DeleteProductStatus.Deleted => Results.NoContent(),
        DeleteProductStatus.NotFound => Results.NotFound(),
        _ => Results.Conflict(new
        {
            error = "این کالا سابقه گردش انبار دارد و قابل حذف نیست؛ به‌جای حذف، آن را غیرفعال کنید."
        })
    };
});

// نمای موجودی تمام کالاها
app.MapGet("/api/v1/inventory", async (HasebDbContext db) =>
{
    var result = await db.Products.AsNoTracking()
        .Where(p => p.IsActive)
        .Select(p => new
        {
            productId = p.Id,
            code = p.Code,
            name = p.Name,
            category = p.Category,
            unit = p.Unit,
            quantity = db.Inventories.Where(i => i.ProductId == p.Id)
                .Select(i => (decimal?)i.Quantity).FirstOrDefault() ?? 0,
            minimumQuantity = db.Inventories.Where(i => i.ProductId == p.Id)
                .Select(i => (decimal?)i.MinimumQuantity).FirstOrDefault() ?? 0
        })
        .ToListAsync();

    return Results.Ok(result.Select(x => new
    {
        x.productId, x.code, x.name, x.category, x.unit,
        x.quantity, x.minimumQuantity,
        isLowStock = x.quantity <= x.minimumQuantity
    }));
});

// تنظیم حداقل موجودی
app.MapPut("/api/v1/inventory/{productId:int}/minimum", async (
    int productId, MinimumStockInput input, HasebDbContext db) =>
{
    if (input.MinimumQuantity < 0)
        return Results.BadRequest(new { error = "حداقل موجودی نمی‌تواند منفی باشد." });

    if (!await db.Products.AnyAsync(p => p.Id == productId))
        return Results.NotFound(new { error = "کالا پیدا نشد." });

    var inventory = await db.Inventories.SingleOrDefaultAsync(i => i.ProductId == productId);
    if (inventory is null)
    {
        inventory = new Inventory { ProductId = productId, Quantity = 0 };
        db.Inventories.Add(inventory);
    }

    inventory.MinimumQuantity = input.MinimumQuantity;
    inventory.UpdatedAt = DateTime.UtcNow;

    // حداقل موجودی در مدل جدید به تفکیک انبار است؛ دوره گذار هر دو را همگام نگه می‌دارد.
    var warehouse = await InventoryService.EnsureDefaultWarehouseAsync(db);
    var setting = await db.WarehouseProductSettings.SingleOrDefaultAsync(
        x => x.WarehouseId == warehouse.Id && x.ProductId == productId);
    if (setting is null)
    {
        setting = new WarehouseProductSetting { WarehouseId = warehouse.Id, ProductId = productId };
        db.WarehouseProductSettings.Add(setting);
    }
    setting.MinimumQuantity = input.MinimumQuantity;
    await db.SaveChangesAsync();

    return Results.Ok(new { inventory.ProductId, inventory.Quantity, inventory.MinimumQuantity });
});

// ثبت ورود یا خروج کالا
// کلید Idempotency از هدر Idempotency-Key یا فیلد idempotencyKey بدنه خوانده می‌شود؛
// تکرار درخواست با همان کلید، گردش قبلی را برمی‌گرداند و موجودی را دوباره تغییر نمی‌دهد.
app.MapPost("/api/v1/inventory/movements", async (
    MovementInput input, HttpRequest request, HasebDbContext db) =>
{
    var idempotencyKey = request.Headers["Idempotency-Key"].FirstOrDefault()
        ?? input.IdempotencyKey;

    var result = await InventoryService.CreateMovementAsync(
        db, input.ProductId, input.Type, input.Quantity, input.Description, idempotencyKey);

    if (result.Status == MovementStatus.NotFound)
        return Results.NotFound(new { error = result.Error });
    if (result.Status == MovementStatus.BadRequest)
        return result.Available is null
            ? Results.BadRequest(new { error = result.Error })
            : Results.BadRequest(new { error = result.Error, available = result.Available });

    var movement = result.Movement!;
    var body = new
    {
        movement.Id, movement.ProductId, movement.Type, movement.MovementType,
        movement.WarehouseId, movement.StockBatchId,
        movement.Quantity, movement.BalanceAfter,
        movement.Description, movement.CreatedAt, movement.IdempotencyKey,
        productName = result.Product?.Name,
        unit = result.Product?.Unit
    };

    return result.Status == MovementStatus.Replayed
        ? Results.Ok(body)
        : Results.Created($"/api/v1/inventory/movements/{movement.Id}", body);
});

// تاریخچه سراسری گردش انبار؛ جدیدترین ۲۰۰ رویداد
app.MapGet("/api/v1/inventory/movements", async (HasebDbContext db) =>
{
    var movements = await db.StockMovements.AsNoTracking()
        .OrderByDescending(m => m.CreatedAt)
        .ThenByDescending(m => m.Id)
        .Take(200)
        .Select(m => new
        {
            m.Id, m.ProductId, productName = m.Product!.Name, productCode = m.Product.Code,
            m.Type, m.Quantity, m.BalanceAfter, m.Description, m.CreatedAt,
            unit = m.Product.Unit
        })
        .ToListAsync();

    return Results.Ok(movements);
});

// تاریخچه گردش یک کالا
app.MapGet("/api/v1/inventory/{productId:int}/movements", async (
    int productId, HasebDbContext db) =>
{
    if (!await db.Products.AnyAsync(p => p.Id == productId))
        return Results.NotFound();

    var movements = await db.StockMovements.AsNoTracking()
        .Where(m => m.ProductId == productId)
        .OrderByDescending(m => m.CreatedAt)
        .Take(200)
        .Select(m => new
        {
            m.Id, m.ProductId, m.Type, m.Quantity,
            m.BalanceAfter, m.Description, m.CreatedAt
        })
        .ToListAsync();

    return Results.Ok(movements);
});

// هشدار کالاهای زیر حداقل موجودی
app.MapGet("/api/v1/inventory/low-stock", async (HasebDbContext db) =>
{
    // کالاهای فعال بدون رکورد موجودی نیز در نمای موجودی با مقدار صفر نمایش داده می‌شوند.
    // این endpoint باید همان منطق را داشته باشد تا هشدار کمبود موجودی ناقص نباشد.
    var inventory = await db.Products.AsNoTracking()
        .Where(p => p.IsActive)
        .Select(p => new
        {
            productId = p.Id,
            productName = p.Name,
            code = p.Code,
            quantity = db.Inventories.Where(i => i.ProductId == p.Id)
                .Select(i => (decimal?)i.Quantity).FirstOrDefault() ?? 0,
            minimumQuantity = db.Inventories.Where(i => i.ProductId == p.Id)
                .Select(i => (decimal?)i.MinimumQuantity).FirstOrDefault() ?? 0,
            unit = p.Unit
        })
        .ToListAsync();

    var result = inventory
        .Where(i => i.quantity <= i.minimumQuantity)
        .OrderBy(i => i.quantity)
        .ToList();

    return Results.Ok(result);
});

// انبارها (فاز ۱: خواندن؛ مدیریت انبار در فازهای بعد)
app.MapGet("/api/v1/warehouses", async (HasebDbContext db) =>
    Results.Ok(await db.Warehouses.AsNoTracking().OrderBy(w => w.Id)
        .Select(w => new { w.Id, w.BranchId, w.Code, w.Name, w.Type, w.IsActive })
        .ToListAsync()));

// مانده موجودی به تفکیک انبار و بچ (فاز ۱)
app.MapGet("/api/v1/inventory/balances", async (
    int? warehouseId, int? productId, HasebDbContext db) =>
{
    var query = db.InventoryBalances.AsNoTracking().AsQueryable();
    if (warehouseId is not null)
        query = query.Where(b => b.WarehouseId == warehouseId);
    if (productId is not null)
        query = query.Where(b => b.ProductId == productId);

    var balances = await query
        .OrderBy(b => b.WarehouseId).ThenBy(b => b.ProductId).ThenBy(b => b.StockBatchId)
        .Select(b => new
        {
            b.Id,
            b.WarehouseId,
            warehouseCode = b.Warehouse!.Code,
            warehouseName = b.Warehouse.Name,
            warehouseType = b.Warehouse.Type,
            b.ProductId,
            productCode = b.Product!.Code,
            productName = b.Product.Name,
            unit = b.Product.Unit,
            b.StockBatchId,
            batchCode = b.StockBatch!.BatchCode,
            expiryDate = b.StockBatch.ExpiryDate,
            isLegacyBatch = b.StockBatch.IsLegacy,
            b.Quantity,
            b.ReservedQuantity,
            availableQuantity = b.Quantity - b.ReservedQuantity,
            b.UpdatedAt
        })
        .ToListAsync();

    return Results.Ok(balances);
});

app.Run();

record ProductInput(string Code, string Name, string? Category, string? Unit, decimal Price, bool IsActive = true,
    bool TrackBatch = true, bool TrackExpiry = true, int? ShelfLifeDays = null);
record MinimumStockInput(decimal MinimumQuantity);
record MovementInput(int ProductId, string Type, decimal Quantity, string? Description, string? IdempotencyKey = null);
