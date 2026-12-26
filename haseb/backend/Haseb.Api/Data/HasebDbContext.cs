using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Data;

public class HasebDbContext(DbContextOptions<HasebDbContext> options)
    : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Inventory> Inventories => Set<Inventory>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Branch> Branches => Set<Branch>();
    public DbSet<Warehouse> Warehouses => Set<Warehouse>();
    public DbSet<WarehouseProductSetting> WarehouseProductSettings => Set<WarehouseProductSetting>();
    public DbSet<StockBatch> StockBatches => Set<StockBatch>();
    public DbSet<InventoryBalance> InventoryBalances => Set<InventoryBalance>();
    public DbSet<ProductUnitConversion> ProductUnitConversions => Set<ProductUnitConversion>();
    public DbSet<StockReservation> StockReservations => Set<StockReservation>();
    public DbSet<ReservationAllocation> ReservationAllocations => Set<ReservationAllocation>();
    public DbSet<ReservationOperation> ReservationOperations => Set<ReservationOperation>();
    public DbSet<StockTransfer> StockTransfers => Set<StockTransfer>();
    public DbSet<StockTransferLine> StockTransferLines => Set<StockTransferLine>();
    public DbSet<TransferOperation> TransferOperations => Set<TransferOperation>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<PriceList> PriceLists => Set<PriceList>();
    public DbSet<PriceListItem> PriceListItems => Set<PriceListItem>();
    public DbSet<SalesOrder> SalesOrders => Set<SalesOrder>();
    public DbSet<SalesOrderLine> SalesOrderLines => Set<SalesOrderLine>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.HasIndex(p => p.Code).IsUnique();
            entity.Property(p => p.Code).HasMaxLength(50).IsRequired();
            entity.Property(p => p.Name).HasMaxLength(200).IsRequired();
            entity.Property(p => p.Category).HasMaxLength(100);
            entity.Property(p => p.Unit).HasMaxLength(30);
            entity.Property(p => p.Price).HasPrecision(18, 2);
            entity.Property(p => p.TrackBatch).HasDefaultValue(true);
            entity.Property(p => p.TrackExpiry).HasDefaultValue(true);
        });

        // جدول موجودی قدیمی در دوره گذار می‌ماند و پس از اطمینان از آشتی مانده‌ها
        // در یک Migration جدا حذف می‌شود (سند طراحی، بخش ۵).
        modelBuilder.Entity<Inventory>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.HasIndex(i => i.ProductId).IsUnique();
            entity.Property(i => i.Quantity).HasPrecision(18, 3);
            entity.Property(i => i.MinimumQuantity).HasPrecision(18, 3);
            entity.HasOne(i => i.Product).WithOne()
                .HasForeignKey<Inventory>(i => i.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Company>(entity =>
        {
            entity.Property(c => c.Name).HasMaxLength(200).IsRequired();
        });

        modelBuilder.Entity<Branch>(entity =>
        {
            entity.Property(b => b.Name).HasMaxLength(200).IsRequired();
            entity.HasOne(b => b.Company).WithMany()
                .HasForeignKey(b => b.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Warehouse>(entity =>
        {
            entity.Property(w => w.Code).HasMaxLength(30).IsRequired();
            entity.Property(w => w.Name).HasMaxLength(200).IsRequired();
            entity.Property(w => w.Type).HasMaxLength(20).IsRequired();
            entity.HasIndex(w => new { w.BranchId, w.Code }).IsUnique();
            entity.HasOne(w => w.Branch).WithMany()
                .HasForeignKey(w => w.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WarehouseProductSetting>(entity =>
        {
            entity.Property(s => s.MinimumQuantity).HasPrecision(18, 3);
            entity.HasIndex(s => new { s.WarehouseId, s.ProductId }).IsUnique();
            entity.HasOne(s => s.Warehouse).WithMany()
                .HasForeignKey(s => s.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(s => s.Product).WithMany()
                .HasForeignKey(s => s.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockBatch>(entity =>
        {
            entity.Property(b => b.BatchCode).HasMaxLength(100).IsRequired();
            entity.Property(b => b.UnitCost).HasPrecision(18, 2);
            // یک محموله دوبار با دو رکورد ساخته نمی‌شود.
            entity.HasIndex(b => new { b.ProductId, b.BatchCode, b.ExpiryDate })
                .IsUnique()
                .HasFilter("\"ExpiryDate\" IS NOT NULL");
            entity.HasIndex(b => new { b.ProductId, b.BatchCode })
                .IsUnique()
                .HasFilter("\"ExpiryDate\" IS NULL");
            entity.HasOne(b => b.Product).WithMany()
                .HasForeignKey(b => b.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<InventoryBalance>(entity =>
        {
            entity.Property(b => b.Quantity).HasPrecision(18, 3);
            entity.Property(b => b.ReservedQuantity).HasPrecision(18, 3);
            entity.HasIndex(b => new { b.WarehouseId, b.ProductId, b.StockBatchId }).IsUnique();
            entity.HasOne(b => b.Warehouse).WithMany()
                .HasForeignKey(b => b.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(b => b.Product).WithMany()
                .HasForeignKey(b => b.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(b => b.StockBatch).WithMany()
                .HasForeignKey(b => b.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ProductUnitConversion>(entity =>
        {
            entity.Property(c => c.UnitName).HasMaxLength(30).IsRequired();
            entity.Property(c => c.FactorToBase).HasPrecision(18, 6);
            entity.HasIndex(c => new { c.ProductId, c.UnitName }).IsUnique();
            entity.HasOne(c => c.Product).WithMany()
                .HasForeignKey(c => c.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockMovement>(entity =>
        {
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Type).HasMaxLength(20).IsRequired();
            entity.Property(m => m.MovementType).HasMaxLength(30).IsRequired()
                .HasDefaultValue(MovementTypes.AdjustmentIn);
            entity.Property(m => m.Quantity).HasPrecision(18, 3);
            entity.Property(m => m.BalanceAfter).HasPrecision(18, 3);
            entity.Property(m => m.Description).HasMaxLength(500);
            entity.Property(m => m.ReferenceType).HasMaxLength(50);
            entity.Property(m => m.OriginalQuantity).HasPrecision(18, 3);
            entity.Property(m => m.OriginalUnit).HasMaxLength(30);
            entity.Property(m => m.IdempotencyKey).HasMaxLength(100);
            entity.HasOne(m => m.Product).WithMany()
                .HasForeignKey(m => m.ProductId)
                // تاریخچه گردش انبار با حذف کالا از بین نمی‌رود.
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(m => m.Warehouse).WithMany()
                .HasForeignKey(m => m.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(m => m.StockBatch).WithMany()
                .HasForeignKey(m => m.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(m => new { m.ProductId, m.CreatedAt });
            entity.HasIndex(m => new { m.WarehouseId, m.ProductId, m.StockBatchId });
            // هر کلید Idempotency فقط یک بار ثبت می‌شود؛ ردیف‌های بدون کلید آزادند.
            entity.HasIndex(m => m.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
        });

        modelBuilder.Entity<StockReservation>(entity =>
        {
            entity.Property(r => r.ReferenceType).HasMaxLength(50);
            entity.Property(r => r.Status).HasMaxLength(20).IsRequired();
            entity.Property(r => r.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(r => r.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasOne(r => r.Warehouse).WithMany()
                .HasForeignKey(r => r.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(r => r.Allocations).WithOne(a => a.StockReservation)
                .HasForeignKey(a => a.StockReservationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReservationAllocation>(entity =>
        {
            entity.Property(a => a.Quantity).HasPrecision(18, 3);
            entity.Property(a => a.ConsumedQuantity).HasPrecision(18, 3);
            entity.Property(a => a.ReleasedQuantity).HasPrecision(18, 3);
            entity.HasOne(a => a.Product).WithMany()
                .HasForeignKey(a => a.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.StockBatch).WithMany()
                .HasForeignKey(a => a.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ReservationOperation>(entity =>
        {
            entity.Property(o => o.OperationType).HasMaxLength(20).IsRequired();
            entity.Property(o => o.Quantity).HasPrecision(18, 3);
            entity.Property(o => o.IdempotencyKey).HasMaxLength(100).IsRequired();
            // هر کلید عملیات فقط یک بار ثبت می‌شود.
            entity.HasIndex(o => o.IdempotencyKey).IsUnique();
            entity.HasOne(o => o.StockReservation).WithMany()
                .HasForeignKey(o => o.StockReservationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockTransfer>(entity =>
        {
            entity.Property(t => t.Status).HasMaxLength(20).IsRequired();
            entity.Property(t => t.Reason).HasMaxLength(500);
            entity.Property(t => t.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(t => t.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasOne(t => t.FromWarehouse).WithMany()
                .HasForeignKey(t => t.FromWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.ToWarehouse).WithMany()
                .HasForeignKey(t => t.ToWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.TransitWarehouse).WithMany()
                .HasForeignKey(t => t.TransitWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(t => t.Lines).WithOne(l => l.StockTransfer)
                .HasForeignKey(l => l.StockTransferId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<StockTransferLine>(entity =>
        {
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.ReceivedQuantity).HasPrecision(18, 3);
            entity.Property(l => l.ShortageQuantity).HasPrecision(18, 3);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TransferOperation>(entity =>
        {
            entity.Property(o => o.OperationType).HasMaxLength(20).IsRequired();
            entity.Property(o => o.Quantity).HasPrecision(18, 3);
            entity.Property(o => o.IdempotencyKey).HasMaxLength(100).IsRequired();
            // هر کلید عملیات فقط یک بار ثبت می‌شود.
            entity.HasIndex(o => o.IdempotencyKey).IsUnique();
            entity.HasOne(o => o.StockTransfer).WithMany()
                .HasForeignKey(o => o.StockTransferId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        // مشتری و لیست قیمت (فاز A چرخه‌ی مشتری و سفارش).
        modelBuilder.Entity<Customer>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Code).HasMaxLength(50).IsRequired();
            entity.Property(c => c.Name).HasMaxLength(200).IsRequired();
            entity.Property(c => c.Type).HasMaxLength(20).IsRequired()
                .HasDefaultValue(CustomerTypes.Retail);
            entity.Property(c => c.ContactName).HasMaxLength(200);
            entity.Property(c => c.Phone).HasMaxLength(30);
            entity.Property(c => c.City).HasMaxLength(100);
            entity.Property(c => c.Address).HasMaxLength(500);
            entity.Property(c => c.TaxId).HasMaxLength(50);
            entity.Property(c => c.CreditLimit).HasPrecision(18, 2);
            entity.Property(c => c.PaymentTermsDays).HasDefaultValue(30);
            entity.Property(c => c.IdempotencyKey).HasMaxLength(100);
            // کد مشتری در هر شعبه یکتاست تا چندشعبه‌ای شدن بعداً محدود نشود.
            entity.HasIndex(c => new { c.BranchId, c.Code }).IsUnique();
            entity.HasIndex(c => c.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(c => c.IsActive);
            entity.HasOne(c => c.Branch).WithMany()
                .HasForeignKey(c => c.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
            // لیست قیمت دارای مشتری حذف نمی‌شود؛ اول انتساب برداشته یا لیست
            // غیرفعال می‌شود تا قیمت‌گذاری مشتری بی‌صدا عوض نشود.
            entity.HasOne(c => c.PriceList).WithMany()
                .HasForeignKey(c => c.PriceListId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PriceList>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Code).HasMaxLength(50).IsRequired();
            entity.Property(l => l.Name).HasMaxLength(200).IsRequired();
            entity.Property(l => l.Description).HasMaxLength(500);
            entity.Property(l => l.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(l => l.Code).IsUnique();
            entity.HasIndex(l => l.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            // حداکثر یک لیست پیش‌فرض فعال در کل سامانه.
            entity.HasIndex(l => l.IsDefault)
                .IsUnique()
                .HasFilter("\"IsDefault\" = TRUE AND \"IsActive\" = TRUE");
            entity.HasOne(l => l.Branch).WithMany()
                .HasForeignKey(l => l.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
            // ردیف قیمت فرزند واقعی لیست است و بدون آن معنا ندارد؛ حذف لیست
            // فقط وقتی مجاز است که مشتری منتسب نداشته باشد (سرویس بررسی می‌کند)
            // و قیمت سفارش‌ها عکس‌برداری می‌شود، پس ردیف‌ها همراه لیست می‌روند.
            entity.HasMany(l => l.Items).WithOne(i => i.PriceList)
                .HasForeignKey(i => i.PriceListId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PriceListItem>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.Property(i => i.UnitPrice).HasPrecision(18, 2);
            entity.HasIndex(i => new { i.PriceListId, i.ProductId });
            // کالای دارای ردیف قیمت حذف نمی‌شود تا لیست قیمت بی‌صدا ناقص نشود.
            entity.HasOne(i => i.Product).WithMany()
                .HasForeignKey(i => i.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        // سفارش فروش و ردیف‌هایش (فاز B چرخه‌ی مشتری و سفارش).
        modelBuilder.Entity<SalesOrder>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.OrderNumber).HasMaxLength(30).IsRequired();
            entity.Property(o => o.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(SalesOrderStatuses.Draft);
            entity.Property(o => o.Notes).HasMaxLength(1000);
            entity.Property(o => o.OrderDiscountPercent).HasPrecision(9, 4);
            entity.Property(o => o.OrderDiscountAmount).HasPrecision(18, 2);
            entity.Property(o => o.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(o => o.Subtotal).HasPrecision(18, 2);
            entity.Property(o => o.LineDiscountTotal).HasPrecision(18, 2);
            entity.Property(o => o.OrderDiscountTotal).HasPrecision(18, 2);
            entity.Property(o => o.TaxTotal).HasPrecision(18, 2);
            entity.Property(o => o.GrandTotal).HasPrecision(18, 2);
            entity.Property(o => o.CreditApprovalReason).HasMaxLength(500);
            entity.Property(o => o.DiscountApprovalReason).HasMaxLength(500);
            entity.Property(o => o.ApprovedBy).HasMaxLength(200);
            entity.Property(o => o.CancelReason).HasMaxLength(500);
            entity.Property(o => o.IdempotencyKey).HasMaxLength(100);
            entity.Property(o => o.ConfirmIdempotencyKey).HasMaxLength(100);
            entity.Property(o => o.CancelIdempotencyKey).HasMaxLength(100);
            // شماره‌ی سند یکتاست؛ ردیف تازه پیش از شماره‌گذاری رشته‌ی خالی دارد
            // و فیلتر، آن لحظه‌ی گذرا را از یکتایی بیرون می‌گذارد.
            entity.HasIndex(o => o.OrderNumber).IsUnique()
                .HasFilter("\"OrderNumber\" <> ''");
            entity.HasIndex(o => o.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(o => new { o.CustomerId, o.Status });
            entity.HasIndex(o => o.Status);
            // مشتری و انبار دارای سفارش حذف نمی‌شوند؛ سابقه‌ی فروش حفظ می‌شود.
            entity.HasOne(o => o.Customer).WithMany()
                .HasForeignKey(o => o.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(o => o.Warehouse).WithMany()
                .HasForeignKey(o => o.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(o => o.Reservation).WithMany()
                .HasForeignKey(o => o.ReservationId)
                .OnDelete(DeleteBehavior.Restrict);
            // ردیف فرزند واقعی سفارش است؛ فقط پیش‌نویس ویرایش می‌شود و ردیف‌های
            // پیش‌نویس هنگام ویرایش جایگزین می‌شوند.
            entity.HasMany(o => o.Lines).WithOne(l => l.SalesOrder)
                .HasForeignKey(l => l.SalesOrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SalesOrderLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.Unit).HasMaxLength(30).IsRequired();
            entity.Property(l => l.BaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.UnitPrice).HasPrecision(18, 2);
            entity.Property(l => l.PriceSource).HasMaxLength(30).IsRequired();
            entity.Property(l => l.DiscountPercent).HasPrecision(9, 4);
            entity.Property(l => l.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(l => l.LineSubtotal).HasPrecision(18, 2);
            entity.Property(l => l.LineDiscountAmount).HasPrecision(18, 2);
            entity.Property(l => l.OrderDiscountAllocated).HasPrecision(18, 2);
            entity.Property(l => l.LineTaxAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTotal).HasPrecision(18, 2);
            entity.Property(l => l.DeliveredQuantity).HasPrecision(18, 3);
            entity.Property(l => l.ReturnedQuantity).HasPrecision(18, 3);
            entity.HasIndex(l => new { l.SalesOrderId, l.SortOrder });
            // کالای دارای ردیف سفارش حذف نمی‌شود تا سند فروش ناقص نشود.
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

    }
}
