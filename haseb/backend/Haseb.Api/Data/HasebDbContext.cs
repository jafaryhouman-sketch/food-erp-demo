using Haseb.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Haseb.Api.Data;

public class HasebDbContext(DbContextOptions<HasebDbContext> options)
    : DbContext(options)
{
    // محدوده‌ی شعبه‌ی درخواست جاری؛ از claim توکن در میان‌افزار تنظیم
    // می‌شود. خالی یعنی مدیر سیستم/بدون شعبه و دسترسی همه‌ی شعبه‌ها.
    // فیلترهای سراسری زیر IDOR شعبه‌ای را در لایه‌ی داده می‌بندند:
    // رکورد شعبه‌ی دیگر برای کاربر شعبه‌دار اصلاً دیده نمی‌شود (۴۰۴).
    public int? BranchScopeId { get; set; }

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
    public DbSet<SalesLoading> SalesLoadings => Set<SalesLoading>();
    public DbSet<SalesLoadingLine> SalesLoadingLines => Set<SalesLoadingLine>();
    public DbSet<SalesDelivery> SalesDeliveries => Set<SalesDelivery>();
    public DbSet<SalesDeliveryLine> SalesDeliveryLines => Set<SalesDeliveryLine>();
    public DbSet<SalesInvoice> SalesInvoices => Set<SalesInvoice>();
    public DbSet<SalesInvoiceLine> SalesInvoiceLines => Set<SalesInvoiceLine>();
    public DbSet<SalesReturn> SalesReturns => Set<SalesReturn>();
    public DbSet<SalesReturnLine> SalesReturnLines => Set<SalesReturnLine>();
    public DbSet<CustomerPayment> CustomerPayments => Set<CustomerPayment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<CustomerCreditApplication> CustomerCreditApplications => Set<CustomerCreditApplication>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<Permission> Permissions => Set<Permission>();
    public DbSet<UserRole> UserRoles => Set<UserRole>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<Supplier> Suppliers => Set<Supplier>();
    public DbSet<PurchaseOrder> PurchaseOrders => Set<PurchaseOrder>();
    public DbSet<PurchaseOrderLine> PurchaseOrderLines => Set<PurchaseOrderLine>();
    public DbSet<PurchaseReceipt> PurchaseReceipts => Set<PurchaseReceipt>();
    public DbSet<PurchaseReceiptLine> PurchaseReceiptLines => Set<PurchaseReceiptLine>();
    public DbSet<PurchaseInvoice> PurchaseInvoices => Set<PurchaseInvoice>();
    public DbSet<PurchaseInvoiceLine> PurchaseInvoiceLines => Set<PurchaseInvoiceLine>();
    public DbSet<SupplierPayment> SupplierPayments => Set<SupplierPayment>();
    public DbSet<SupplierPaymentAllocation> SupplierPaymentAllocations => Set<SupplierPaymentAllocation>();
    public DbSet<SupplierCreditApplication> SupplierCreditApplications => Set<SupplierCreditApplication>();
    public DbSet<PurchaseReturn> PurchaseReturns => Set<PurchaseReturn>();
    public DbSet<PurchaseReturnLine> PurchaseReturnLines => Set<PurchaseReturnLine>();
    public DbSet<TreasuryAccount> TreasuryAccounts => Set<TreasuryAccount>();
    public DbSet<FinanceCategory> FinanceCategories => Set<FinanceCategory>();
    public DbSet<FinancialDocument> FinancialDocuments => Set<FinancialDocument>();
    public DbSet<FinancialEntry> FinancialEntries => Set<FinancialEntry>();
    public DbSet<Cheque> Cheques => Set<Cheque>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<Driver> Drivers => Set<Driver>();
    public DbSet<DistributionRoute> DistributionRoutes => Set<DistributionRoute>();
    public DbSet<DistributionTrip> DistributionTrips => Set<DistributionTrip>();
    public DbSet<TripStop> TripStops => Set<TripStop>();
    public DbSet<DriverCollection> DriverCollections => Set<DriverCollection>();
    public DbSet<TripStockDisposition> TripStockDispositions =>
        Set<TripStockDisposition>();
    public DbSet<TripStockDispositionLine> TripStockDispositionLines =>
        Set<TripStockDispositionLine>();
    public DbSet<DriverHandover> DriverHandovers => Set<DriverHandover>();
    public DbSet<DriverHandoverLine> DriverHandoverLines =>
        Set<DriverHandoverLine>();

    public DbSet<PosShift> PosShifts => Set<PosShift>();
    public DbSet<PosSale> PosSales => Set<PosSale>();
    public DbSet<PosSaleLine> PosSaleLines => Set<PosSaleLine>();
    public DbSet<ShelfSlot> ShelfSlots => Set<ShelfSlot>();
    public DbSet<VisualCountSession> VisualCountSessions => Set<VisualCountSession>();
    public DbSet<VisualCountLine> VisualCountLines => Set<VisualCountLine>();
    public DbSet<StocktakeSession> StocktakeSessions => Set<StocktakeSession>();
    public DbSet<StocktakeLine> StocktakeLines => Set<StocktakeLine>();
    public DbSet<ChartAccount> ChartAccounts => Set<ChartAccount>();
    public DbSet<AccountingPeriod> AccountingPeriods => Set<AccountingPeriod>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<JournalLine> JournalLines => Set<JournalLine>();
    public DbSet<Employee> Employees => Set<Employee>();
    public DbSet<Attendance> Attendances => Set<Attendance>();
    public DbSet<PayrollRun> PayrollRuns => Set<PayrollRun>();
    public DbSet<Payslip> Payslips => Set<Payslip>();
    public DbSet<EInvoice> EInvoices => Set<EInvoice>();
    public DbSet<DriverLocation> DriverLocations => Set<DriverLocation>();
    public DbSet<AiCountSuggestion> AiCountSuggestions => Set<AiCountSuggestion>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Product>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.HasIndex(p => p.Code).IsUnique();
            entity.HasIndex(p => p.Barcode).IsUnique()
                .HasFilter("\"Barcode\" IS NOT NULL");
            // فهرست صندوق/کالای فعال با مرتب‌سازی نام (فاز D کارایی).
            entity.HasIndex(p => new { p.IsActive, p.Name });
            entity.Property(p => p.Barcode).HasMaxLength(64);
            entity.Property(p => p.Code).HasMaxLength(50).IsRequired();
            entity.Property(p => p.Name).HasMaxLength(200).IsRequired();
            entity.Property(p => p.Category).HasMaxLength(100);
            entity.Property(p => p.Unit).HasMaxLength(30);
            entity.Property(p => p.Price).HasPrecision(18, 2);
            entity.Property(p => p.TaxRatePercent).HasPrecision(9, 4);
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
            entity.HasData(new Company
                { Id = 1, Name = "شرکت پیش‌فرض", IsActive = true });
        });

        modelBuilder.Entity<Branch>(entity =>
        {
            entity.Property(b => b.Name).HasMaxLength(200).IsRequired();
            entity.HasOne(b => b.Company).WithMany()
                .HasForeignKey(b => b.CompanyId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasData(new Branch
            {
                Id = 1, CompanyId = 1, Name = "شعبه اصلی", IsActive = true
            });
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
            // هشدار نزدیک انقضا و فهرست بچ‌ها بر اساس تاریخ انقضا مرتب/
            // فیلتر می‌شوند و ایندکس‌های بالا با ProductId شروع می‌شوند.
            entity.HasIndex(b => b.ExpiryDate)
                .HasFilter("\"ExpiryDate\" IS NOT NULL");
            entity.HasOne(b => b.Product).WithMany()
                .HasForeignKey(b => b.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            // تأمین‌کننده‌ی دارای بچ حذف نمی‌شود (فاز A خرید).
            entity.HasOne(b => b.Supplier).WithMany()
                .HasForeignKey(b => b.SupplierId)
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
            // گزارش گردش انبار در بازه‌ی زمانی (و محدود به انبارهای شعبه).
            entity.HasIndex(m => m.CreatedAt);
            entity.HasIndex(m => new { m.WarehouseId, m.CreatedAt });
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
            entity.Property(c => c.Latitude).HasPrecision(9, 6);
            entity.Property(c => c.Longitude).HasPrecision(9, 6);
            entity.HasIndex(c => c.RouteId);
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
            // مسیر دارای مشتری حذف نمی‌شود؛ اول انتساب برداشته می‌شود
            // تا مشتری بی‌صدا بی‌مسیر نشود (فاز A ناوگان).
            entity.HasOne(c => c.Route).WithMany()
                .HasForeignKey(c => c.RouteId)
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
            entity.Property(o => o.CompletionReason).HasMaxLength(500);
            entity.Property(o => o.CompleteIdempotencyKey).HasMaxLength(100);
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
            // فهرست سفارش با فیلتر انبار+وضعیت.
            entity.HasIndex(o => new { o.WarehouseId, o.Status });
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
            entity.Property(l => l.ApprovedUnitPrice).HasPrecision(18, 2);
            entity.Property(l => l.PriceSource).HasMaxLength(30).IsRequired();
            entity.Property(l => l.DiscountPercent).HasPrecision(9, 4);
            entity.Property(l => l.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(l => l.LineSubtotal).HasPrecision(18, 2);
            entity.Property(l => l.LineDiscountAmount).HasPrecision(18, 2);
            entity.Property(l => l.OrderDiscountAllocated).HasPrecision(18, 2);
            entity.Property(l => l.LineTaxAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTotal).HasPrecision(18, 2);
            entity.Property(l => l.LoadedQuantity).HasPrecision(18, 3);
            entity.Property(l => l.DeliveredQuantity).HasPrecision(18, 3);
            entity.Property(l => l.ReturnedQuantity).HasPrecision(18, 3);
            entity.Property(l => l.RemainingCancelledQuantity).HasPrecision(18, 3);
            entity.HasIndex(l => new { l.SalesOrderId, l.SortOrder });
            // کالای دارای ردیف سفارش حذف نمی‌شود تا سند فروش ناقص نشود.
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // بارگیری، تحویل، فاکتور، مرجوعی و دریافت (فاز C چرخه‌ی مشتری و
        // سفارش). سند نهایی حذف نمی‌شود و همه‌ی ارجاع‌ها Restrict‌اند تا
        // سابقه‌ی فروش و مالی با حذف کالا/مشتری/انبار از بین نرود.
        modelBuilder.Entity<SalesLoading>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.LoadingNumber).HasMaxLength(30).IsRequired();
            entity.Property(l => l.Notes).HasMaxLength(1000);
            entity.Property(l => l.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(l => l.LoadingNumber).IsUnique()
                .HasFilter("\"LoadingNumber\" <> ''");
            entity.HasIndex(l => l.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(l => l.SalesOrderId);
            entity.HasOne(l => l.SalesOrder).WithMany()
                .HasForeignKey(l => l.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.FromWarehouse).WithMany()
                .HasForeignKey(l => l.FromWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.TransitWarehouse).WithMany()
                .HasForeignKey(l => l.TransitWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(l => l.Lines).WithOne(x => x.SalesLoading)
                .HasForeignKey(x => x.SalesLoadingId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesLoadingLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.DeliveredQuantity).HasPrecision(18, 3);
            entity.Property(l => l.ReturnedToWarehouseQuantity).HasPrecision(18, 3);
            entity.HasIndex(l => l.SalesOrderLineId);
            entity.HasOne(l => l.SalesOrderLine).WithMany()
                .HasForeignKey(l => l.SalesOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesDelivery>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.DeliveryNumber).HasMaxLength(30).IsRequired();
            entity.Property(d => d.ReceiverName).HasMaxLength(200);
            entity.Property(d => d.Notes).HasMaxLength(1000);
            entity.Property(d => d.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(d => d.DeliveryNumber).IsUnique()
                .HasFilter("\"DeliveryNumber\" <> ''");
            entity.HasIndex(d => d.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(d => d.SalesOrderId);
            entity.HasOne(d => d.SalesOrder).WithMany()
                .HasForeignKey(d => d.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.Customer).WithMany()
                .HasForeignKey(d => d.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(d => d.Lines).WithOne(x => x.SalesDelivery)
                .HasForeignKey(x => x.SalesDeliveryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.Invoice).WithOne(i => i.SalesDelivery)
                .HasForeignKey<SalesInvoice>(i => i.SalesDeliveryId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesDeliveryLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.HasIndex(l => l.SalesOrderLineId);
            entity.HasOne(l => l.SalesOrderLine).WithMany()
                .HasForeignKey(l => l.SalesOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.SalesLoadingLine).WithMany()
                .HasForeignKey(l => l.SalesLoadingLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesInvoice>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.Property(i => i.InvoiceNumber).HasMaxLength(30).IsRequired();
            entity.Property(i => i.Subtotal).HasPrecision(18, 2);
            entity.Property(i => i.LineDiscountTotal).HasPrecision(18, 2);
            entity.Property(i => i.OrderDiscountTotal).HasPrecision(18, 2);
            entity.Property(i => i.TaxTotal).HasPrecision(18, 2);
            entity.Property(i => i.GrandTotal).HasPrecision(18, 2);
            entity.HasIndex(i => i.InvoiceNumber).IsUnique()
                .HasFilter("\"InvoiceNumber\" <> ''");
            // هر تحویل دقیقاً یک فاکتور دارد؛ فاکتور تکراری برای یک تحویل ممنوع است.
            entity.HasIndex(i => i.SalesDeliveryId).IsUnique();
            entity.HasIndex(i => new { i.CustomerId, i.DueDate });
            entity.HasIndex(i => i.SalesOrderId);
            // گزارش فروش در بازه‌ی صدور و فهرست سررسیدگذشته‌ها.
            entity.HasIndex(i => i.IssuedAt);
            entity.HasIndex(i => i.DueDate);
            entity.HasOne(i => i.Customer).WithMany()
                .HasForeignKey(i => i.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(i => i.SalesOrder).WithMany()
                .HasForeignKey(i => i.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(i => i.Lines).WithOne(x => x.SalesInvoice)
                .HasForeignKey(x => x.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesInvoiceLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.UnitPrice).HasPrecision(18, 2);
            entity.Property(l => l.DiscountPercent).HasPrecision(9, 4);
            entity.Property(l => l.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(l => l.LineSubtotal).HasPrecision(18, 2);
            entity.Property(l => l.LineDiscountAmount).HasPrecision(18, 2);
            entity.Property(l => l.OrderDiscountAllocated).HasPrecision(18, 2);
            entity.Property(l => l.LineTaxAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTotal).HasPrecision(18, 2);
            entity.HasIndex(l => l.SalesOrderLineId);
            entity.HasOne(l => l.SalesOrderLine).WithMany()
                .HasForeignKey(l => l.SalesOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesReturn>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.ReturnNumber).HasMaxLength(30).IsRequired();
            entity.Property(r => r.Status).HasMaxLength(20).IsRequired()
                .HasDefaultValue(SalesReturnStatuses.Received);
            entity.Property(r => r.Reason).HasMaxLength(500).IsRequired();
            entity.Property(r => r.Notes).HasMaxLength(1000);
            entity.Property(r => r.IdempotencyKey).HasMaxLength(100);
            entity.Property(r => r.CreditNoteNumber).HasMaxLength(30);
            entity.Property(r => r.CreditAmount).HasPrecision(18, 2);
            entity.Property(r => r.InspectedBy).HasMaxLength(200);
            entity.Property(r => r.InspectionNotes).HasMaxLength(1000);
            entity.Property(r => r.ApproveIdempotencyKey).HasMaxLength(100);
            entity.HasIndex(r => r.ReturnNumber).IsUnique()
                .HasFilter("\"ReturnNumber\" <> ''");
            entity.HasIndex(r => r.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(r => r.CreditNoteNumber).IsUnique()
                .HasFilter("\"CreditNoteNumber\" IS NOT NULL");
            entity.HasIndex(r => new { r.CustomerId, r.Status });
            entity.HasIndex(r => r.SalesOrderId);
            entity.HasOne(r => r.Customer).WithMany()
                .HasForeignKey(r => r.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.SalesOrder).WithMany()
                .HasForeignKey(r => r.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.SalesInvoice).WithMany()
                .HasForeignKey(r => r.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.QuarantineWarehouse).WithMany()
                .HasForeignKey(r => r.QuarantineWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(r => r.Lines).WithOne(x => x.SalesReturn)
                .HasForeignKey(x => x.SalesReturnId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesReturnLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.AcceptedQuantity).HasPrecision(18, 3);
            entity.Property(l => l.UnitPrice).HasPrecision(18, 2);
            entity.Property(l => l.CreditAmount).HasPrecision(18, 2);
            entity.HasIndex(l => l.SalesOrderLineId);
            entity.HasOne(l => l.SalesOrderLine).WithMany()
                .HasForeignKey(l => l.SalesOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerPayment>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.PaymentNumber).HasMaxLength(30).IsRequired();
            entity.Property(p => p.Amount).HasPrecision(18, 2);
            entity.Property(p => p.Method).HasMaxLength(20).IsRequired()
                .HasDefaultValue(PaymentMethods.Cash);
            entity.Property(p => p.Reference).HasMaxLength(200);
            entity.Property(p => p.Notes).HasMaxLength(1000);
            entity.Property(p => p.IdempotencyKey).HasMaxLength(100);
            entity.Property(p => p.ReversalReason).HasMaxLength(500);
            entity.Property(p => p.ReverseIdempotencyKey).HasMaxLength(100);
            entity.HasIndex(p => p.PaymentNumber).IsUnique()
                .HasFilter("\"PaymentNumber\" <> ''");
            entity.HasIndex(p => p.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(p => new { p.CustomerId, p.PaymentDate });
            entity.HasOne(p => p.Customer).WithMany()
                .HasForeignKey(p => p.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(p => p.TreasuryAccount).WithMany()
                .HasForeignKey(p => p.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(p => p.Allocations).WithOne(a => a.CustomerPayment)
                .HasForeignKey(a => a.CustomerPaymentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PaymentAllocation>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Amount).HasPrecision(18, 2);
            entity.HasIndex(a => a.SalesInvoiceId);
            entity.HasOne(a => a.SalesInvoice).WithMany()
                .HasForeignKey(a => a.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerCreditApplication>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.SourceType).HasMaxLength(20).IsRequired();
            entity.Property(a => a.Amount).HasPrecision(18, 2);
            entity.HasIndex(a => new { a.SourceType, a.SourceId });
            entity.HasIndex(a => a.SalesInvoiceId);
            entity.HasOne(a => a.Customer).WithMany()
                .HasForeignKey(a => a.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.SalesInvoice).WithMany()
                .HasForeignKey(a => a.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // هویت و دسترسی (فاز A احراز هویت؛ سند طراحی auth-roles-audit-fa).
        modelBuilder.Entity<AppUser>(entity =>
        {
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Username).HasMaxLength(50).IsRequired();
            entity.Property(u => u.UsernameNormalized).HasMaxLength(50).IsRequired();
            entity.HasIndex(u => u.UsernameNormalized).IsUnique();
            entity.Property(u => u.DisplayName).HasMaxLength(200).IsRequired();
            entity.Property(u => u.PasswordHash).HasMaxLength(500).IsRequired();
            // مشتریِ دارای حساب درگاه حذف فیزیکی نمی‌شود تا حساب بی‌صاحب نماند.
            entity.HasIndex(u => u.CustomerId);
            entity.HasOne(u => u.Customer).WithMany()
                .HasForeignKey(u => u.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            // شعبه‌ی دارای کاربر حذف نمی‌شود تا ایزولاسیون بی‌صاحب نماند.
            entity.HasIndex(u => u.BranchId);
            entity.HasOne(u => u.Branch).WithMany()
                .HasForeignKey(u => u.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Role>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Code).HasMaxLength(50).IsRequired();
            entity.HasIndex(r => r.Code).IsUnique();
            entity.Property(r => r.NameFa).HasMaxLength(100).IsRequired();
            entity.Property(r => r.DescriptionFa).HasMaxLength(300);
            entity.HasData(AuthSeed.Roles);
        });

        modelBuilder.Entity<Permission>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Code).HasMaxLength(80).IsRequired();
            entity.HasIndex(p => p.Code).IsUnique();
            entity.Property(p => p.NameFa).HasMaxLength(150).IsRequired();
            entity.Property(p => p.CategoryFa).HasMaxLength(80).IsRequired();
            entity.HasData(AuthSeed.Permissions);
        });

        modelBuilder.Entity<UserRole>(entity =>
        {
            entity.HasKey(ur => new { ur.UserId, ur.RoleId });
            entity.HasOne(ur => ur.User).WithMany()
                .HasForeignKey(ur => ur.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(ur => ur.Role).WithMany()
                .HasForeignKey(ur => ur.RoleId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<RolePermission>(entity =>
        {
            entity.HasKey(rp => new { rp.RoleId, rp.PermissionId });
            entity.HasOne(rp => rp.Role).WithMany()
                .HasForeignKey(rp => rp.RoleId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(rp => rp.Permission).WithMany()
                .HasForeignKey(rp => rp.PermissionId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasData(AuthSeed.RolePermissions);
        });

        modelBuilder.Entity<RefreshToken>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            entity.HasIndex(t => t.TokenHash).IsUnique();
            entity.HasIndex(t => t.FamilyId);
            entity.HasIndex(t => t.UserId);
            entity.Property(t => t.RevocationReason).HasMaxLength(40);
            entity.Property(t => t.CreatedByIp).HasMaxLength(64);
            entity.Property(t => t.UserAgent).HasMaxLength(300);
            entity.HasOne(t => t.User).WithMany()
                .HasForeignKey(t => t.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(t => t.ReplacedBy).WithMany()
                .HasForeignKey(t => t.ReplacedByTokenId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // گزارش ممیزی فقط‌افزودنی با زنجیره‌ی هش (فاز B). هیچ رابطه‌ای به
        // کاربر ندارد تا حذف/غیرفعال‌سازی کاربر سابقه را نشکند؛ trigger
        // جلوگیری از UPDATE/DELETE در Migration ساخته می‌شود.
        modelBuilder.Entity<AuditLog>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.ActorUsername).HasMaxLength(100).IsRequired();
            entity.Property(a => a.ActorDisplayName).HasMaxLength(200);
            entity.Property(a => a.Action).HasMaxLength(100).IsRequired();
            entity.Property(a => a.EntityType).HasMaxLength(100).IsRequired();
            entity.Property(a => a.EntityId).HasMaxLength(100);
            entity.Property(a => a.Outcome).HasMaxLength(20).IsRequired();
            entity.Property(a => a.Reason).HasMaxLength(1000);
            entity.Property(a => a.IpAddress).HasMaxLength(64);
            entity.Property(a => a.CorrelationId).HasMaxLength(64);
            entity.Property(a => a.PrevHash).HasMaxLength(64).IsRequired();
            entity.Property(a => a.Hash).HasMaxLength(64).IsRequired();
            entity.HasIndex(a => a.OccurredAtUtc);
            entity.HasIndex(a => a.ActorUserId);
            entity.HasIndex(a => a.Action);
            entity.HasIndex(a => new { a.EntityType, a.EntityId });
        });

        // تأمین‌کننده و سفارش خرید (فاز A خرید؛ سند طراحی
        // purchasing-suppliers-fa). سند خرید حذف نمی‌شود و همه‌ی ارجاع‌ها
        // Restrict‌اند تا سابقه‌ی خرید با حذف تأمین‌کننده/کالا/انبار از بین
        // نرود؛ فقط ردیف فرزند پیش‌نویس هنگام ویرایش جایگزین می‌شود.
        modelBuilder.Entity<Supplier>(entity =>
        {
            entity.HasKey(s => s.Id);
            entity.Property(s => s.Code).HasMaxLength(50).IsRequired();
            entity.Property(s => s.Name).HasMaxLength(200).IsRequired();
            entity.Property(s => s.ContactName).HasMaxLength(200);
            entity.Property(s => s.Phone).HasMaxLength(30);
            entity.Property(s => s.Email).HasMaxLength(200);
            entity.Property(s => s.City).HasMaxLength(100);
            entity.Property(s => s.Address).HasMaxLength(500);
            entity.Property(s => s.TaxId).HasMaxLength(50);
            entity.Property(s => s.EconomicCode).HasMaxLength(50);
            entity.Property(s => s.PaymentTermsDays).HasDefaultValue(30);
            entity.Property(s => s.Notes).HasMaxLength(1000);
            entity.Property(s => s.IdempotencyKey).HasMaxLength(100);
            // کد تأمین‌کننده در هر شعبه یکتاست تا چندشعبه‌ای شدن بعداً محدود نشود.
            entity.HasIndex(s => new { s.BranchId, s.Code }).IsUnique();
            entity.HasIndex(s => s.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(s => s.IsActive);
            entity.HasOne(s => s.Branch).WithMany()
                .HasForeignKey(s => s.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseOrder>(entity =>
        {
            entity.HasKey(o => o.Id);
            entity.Property(o => o.OrderNumber).HasMaxLength(30).IsRequired();
            entity.Property(o => o.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PurchaseOrderStatuses.Draft);
            entity.Property(o => o.Notes).HasMaxLength(1000);
            entity.Property(o => o.OrderDiscountPercent).HasPrecision(9, 4);
            entity.Property(o => o.OrderDiscountAmount).HasPrecision(18, 2);
            entity.Property(o => o.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(o => o.Subtotal).HasPrecision(18, 2);
            entity.Property(o => o.LineDiscountTotal).HasPrecision(18, 2);
            entity.Property(o => o.OrderDiscountTotal).HasPrecision(18, 2);
            entity.Property(o => o.TaxTotal).HasPrecision(18, 2);
            entity.Property(o => o.GrandTotal).HasPrecision(18, 2);
            entity.Property(o => o.CancelReason).HasMaxLength(500);
            entity.Property(o => o.CompletionReason).HasMaxLength(500);
            entity.Property(o => o.IdempotencyKey).HasMaxLength(100);
            entity.Property(o => o.ConfirmIdempotencyKey).HasMaxLength(100);
            entity.Property(o => o.CancelIdempotencyKey).HasMaxLength(100);
            entity.Property(o => o.CompleteIdempotencyKey).HasMaxLength(100);
            // شماره‌ی سند یکتاست؛ ردیف تازه پیش از شماره‌گذاری رشته‌ی خالی
            // دارد و فیلتر، آن لحظه‌ی گذرا را از یکتایی بیرون می‌گذارد.
            entity.HasIndex(o => o.OrderNumber).IsUnique()
                .HasFilter("\"OrderNumber\" <> ''");
            entity.HasIndex(o => o.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(o => new { o.SupplierId, o.Status });
            entity.HasIndex(o => o.Status);
            entity.HasOne(o => o.Supplier).WithMany()
                .HasForeignKey(o => o.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(o => o.Warehouse).WithMany()
                .HasForeignKey(o => o.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(o => o.Lines).WithOne(l => l.PurchaseOrder)
                .HasForeignKey(l => l.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseOrderLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.Unit).HasMaxLength(30).IsRequired();
            entity.Property(l => l.ConversionFactorToBase).HasPrecision(18, 6);
            entity.Property(l => l.BaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.UnitCost).HasPrecision(18, 2);
            // بهای واحد پایه از تقسیم بهای واحد واردشده بر ضریب می‌آید و
            // برای بچ/ارزش‌گذاری دقت بیشتری از پول سند می‌خواهد.
            entity.Property(l => l.BaseUnitCost).HasPrecision(18, 4);
            entity.Property(l => l.DiscountPercent).HasPrecision(9, 4);
            entity.Property(l => l.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(l => l.LineSubtotal).HasPrecision(18, 2);
            entity.Property(l => l.LineDiscountAmount).HasPrecision(18, 2);
            entity.Property(l => l.OrderDiscountAllocated).HasPrecision(18, 2);
            entity.Property(l => l.LineTaxAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTotal).HasPrecision(18, 2);
            entity.Property(l => l.ReceivedQuantity).HasPrecision(18, 3);
            entity.Property(l => l.RemainingCancelledQuantity).HasPrecision(18, 3);
            entity.HasIndex(l => new { l.PurchaseOrderId, l.SortOrder });
            // کالای دارای ردیف سفارش خرید حذف نمی‌شود تا سند خرید ناقص نشود.
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // رسید خرید و فاکتور خرید (فاز B خرید؛ سند طراحی بخش‌های ۲٫۳، ۲٫۴
        // و ۴). سند نهایی حذف نمی‌شود و همه‌ی ارجاع‌ها Restrict‌اند؛ فقط
        // ردیف فرزند سند همراه خود سند معنا دارد.
        modelBuilder.Entity<PurchaseReceipt>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.ReceiptNumber).HasMaxLength(30).IsRequired();
            entity.Property(r => r.Notes).HasMaxLength(1000);
            entity.Property(r => r.OverReceiptReason).HasMaxLength(500);
            entity.Property(r => r.WithoutOrderReason).HasMaxLength(500);
            entity.Property(r => r.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(r => r.ReceiptNumber).IsUnique()
                .HasFilter("\"ReceiptNumber\" <> ''");
            entity.HasIndex(r => r.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(r => new { r.SupplierId, r.ReceiptDate });
            entity.HasIndex(r => r.PurchaseOrderId);
            entity.HasOne(r => r.PurchaseOrder).WithMany()
                .HasForeignKey(r => r.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.Supplier).WithMany()
                .HasForeignKey(r => r.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.Warehouse).WithMany()
                .HasForeignKey(r => r.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(r => r.Lines).WithOne(l => l.PurchaseReceipt)
                .HasForeignKey(l => l.PurchaseReceiptId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseReceiptLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.Unit).HasMaxLength(30).IsRequired();
            entity.Property(l => l.ConversionFactorToBase).HasPrecision(18, 6);
            entity.Property(l => l.BaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.RejectedQuantity).HasPrecision(18, 3);
            entity.Property(l => l.RejectedBaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.RejectedDisposition).HasMaxLength(30).IsRequired()
                .HasDefaultValue(RejectedDispositions.None);
            entity.Property(l => l.RejectionReason).HasMaxLength(500);
            entity.Property(l => l.BatchCode).HasMaxLength(100);
            entity.Property(l => l.UnitCost).HasPrecision(18, 2);
            entity.Property(l => l.BaseUnitCost).HasPrecision(18, 4);
            entity.Property(l => l.OrderedBaseUnitCost).HasPrecision(18, 4);
            entity.Property(l => l.CostVarianceAmount).HasPrecision(18, 2);
            entity.HasIndex(l => new { l.PurchaseReceiptId, l.SortOrder });
            entity.HasIndex(l => l.PurchaseOrderLineId);
            entity.HasOne(l => l.PurchaseOrderLine).WithMany()
                .HasForeignKey(l => l.PurchaseOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Warehouse).WithMany()
                .HasForeignKey(l => l.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Warehouse>().WithMany()
                .HasForeignKey(l => l.QuarantineWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseInvoice>(entity =>
        {
            entity.HasKey(i => i.Id);
            entity.Property(i => i.InvoiceNumber).HasMaxLength(30).IsRequired();
            entity.Property(i => i.DocumentType).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PurchaseInvoiceDocumentTypes.Invoice);
            entity.Property(i => i.SupplierInvoiceNumber).HasMaxLength(100).IsRequired();
            entity.Property(i => i.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PurchaseInvoiceStatuses.Finalized);
            entity.Property(i => i.MatchStatus).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PurchaseInvoiceMatchStatuses.Matched);
            entity.Property(i => i.PriceTolerancePercent).HasPrecision(9, 4);
            entity.Property(i => i.MatchExceptionReason).HasMaxLength(500);
            entity.Property(i => i.Notes).HasMaxLength(1000);
            entity.Property(i => i.Subtotal).HasPrecision(18, 2);
            entity.Property(i => i.DiscountTotal).HasPrecision(18, 2);
            entity.Property(i => i.TaxTotal).HasPrecision(18, 2);
            entity.Property(i => i.GrandTotal).HasPrecision(18, 2);
            entity.Property(i => i.ReversalReason).HasMaxLength(500);
            entity.Property(i => i.ReverseIdempotencyKey).HasMaxLength(100);
            entity.Property(i => i.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(i => i.InvoiceNumber).IsUnique()
                .HasFilter("\"InvoiceNumber\" <> ''");
            // شماره‌ی فاکتور نزد تأمین‌کننده برای هر تأمین‌کننده یکتاست؛
            // سند برگشتی همان شماره را نگه می‌دارد و از فیلتر بیرون است.
            entity.HasIndex(i => new { i.SupplierId, i.SupplierInvoiceNumber })
                .IsUnique()
                .HasFilter("\"DocumentType\" = 'Invoice'");
            entity.HasIndex(i => i.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(i => new { i.SupplierId, i.Status });
            entity.HasIndex(i => i.DueDate);
            // گزارش خرید در بازه‌ی تاریخ صدور فاکتور تأمین‌کننده.
            entity.HasIndex(i => i.IssueDate);
            entity.HasOne(i => i.Supplier).WithMany()
                .HasForeignKey(i => i.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(i => i.PurchaseOrder).WithMany()
                .HasForeignKey(i => i.PurchaseOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(i => i.ReversalOfInvoice).WithMany()
                .HasForeignKey(i => i.ReversalOfInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(i => i.Lines).WithOne(l => l.PurchaseInvoice)
                .HasForeignKey(l => l.PurchaseInvoiceId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseInvoiceLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.Unit).HasMaxLength(30).IsRequired();
            entity.Property(l => l.ConversionFactorToBase).HasPrecision(18, 6);
            entity.Property(l => l.BaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.UnitCost).HasPrecision(18, 2);
            entity.Property(l => l.BaseUnitCost).HasPrecision(18, 4);
            entity.Property(l => l.DiscountPercent).HasPrecision(9, 4);
            entity.Property(l => l.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(l => l.LineSubtotal).HasPrecision(18, 2);
            entity.Property(l => l.LineDiscountAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTaxAmount).HasPrecision(18, 2);
            entity.Property(l => l.LineTotal).HasPrecision(18, 2);
            entity.Property(l => l.OrderedBaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.ReceivedBaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.InvoicedBaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.QuantityVariance).HasPrecision(18, 3);
            entity.Property(l => l.OrderedBaseUnitCost).HasPrecision(18, 4);
            entity.Property(l => l.UnitCostVariancePercent).HasPrecision(18, 4);
            entity.HasIndex(l => new { l.PurchaseInvoiceId, l.SortOrder });
            entity.HasIndex(l => l.PurchaseReceiptLineId);
            entity.HasIndex(l => l.PurchaseOrderLineId);
            entity.HasOne(l => l.PurchaseReceiptLine).WithMany()
                .HasForeignKey(l => l.PurchaseReceiptLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.PurchaseOrderLine).WithMany()
                .HasForeignKey(l => l.PurchaseOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // پرداخت به تأمین‌کننده و برگشت کالا (فاز C خرید؛ سند طراحی
        // بخش‌های ۲٫۵ و ۲٫۶). سند مالی حذف نمی‌شود و همه‌ی ارجاع‌ها
        // Restrict‌اند؛ مانده‌ی تأمین‌کننده محاسبه‌ای است و ستون مانده
        // وجود ندارد.
        modelBuilder.Entity<SupplierPayment>(entity =>
        {
            entity.HasKey(p => p.Id);
            entity.Property(p => p.PaymentNumber).HasMaxLength(30).IsRequired();
            entity.Property(p => p.Amount).HasPrecision(18, 2);
            entity.Property(p => p.Method).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PaymentMethods.Cash);
            entity.Property(p => p.Reference).HasMaxLength(200);
            entity.Property(p => p.Notes).HasMaxLength(1000);
            entity.Property(p => p.VarianceApprovalReason).HasMaxLength(500);
            entity.Property(p => p.ReversalReason).HasMaxLength(500);
            entity.Property(p => p.ReverseIdempotencyKey).HasMaxLength(100);
            entity.Property(p => p.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(p => p.PaymentNumber).IsUnique()
                .HasFilter("\"PaymentNumber\" <> ''");
            entity.HasIndex(p => p.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(p => new { p.SupplierId, p.PaymentDate });
            entity.HasOne(p => p.Supplier).WithMany()
                .HasForeignKey(p => p.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(p => p.TreasuryAccount).WithMany()
                .HasForeignKey(p => p.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(p => p.Allocations).WithOne(a => a.SupplierPayment)
                .HasForeignKey(a => a.SupplierPaymentId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SupplierPaymentAllocation>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Amount).HasPrecision(18, 2);
            entity.HasIndex(a => a.PurchaseInvoiceId);
            entity.HasOne(a => a.PurchaseInvoice).WithMany()
                .HasForeignKey(a => a.PurchaseInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SupplierCreditApplication>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.SourceType).HasMaxLength(30).IsRequired();
            entity.Property(a => a.Amount).HasPrecision(18, 2);
            entity.Property(a => a.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(a => a.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(a => new { a.SupplierId, a.SourceType, a.SourceId });
            entity.HasIndex(a => a.PurchaseInvoiceId);
            entity.HasOne(a => a.Supplier).WithMany()
                .HasForeignKey(a => a.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(a => a.PurchaseInvoice).WithMany()
                .HasForeignKey(a => a.PurchaseInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PurchaseReturn>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.ReturnNumber).HasMaxLength(30).IsRequired();
            entity.Property(r => r.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PurchaseReturnStatuses.PendingApproval);
            entity.Property(r => r.Reason).HasMaxLength(500).IsRequired();
            entity.Property(r => r.Notes).HasMaxLength(1000);
            entity.Property(r => r.TotalCreditAmount).HasPrecision(18, 2);
            entity.Property(r => r.CreditAmount).HasPrecision(18, 2);
            entity.Property(r => r.DecisionNotes).HasMaxLength(1000);
            entity.Property(r => r.DecideIdempotencyKey).HasMaxLength(100);
            entity.Property(r => r.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(r => r.ReturnNumber).IsUnique()
                .HasFilter("\"ReturnNumber\" <> ''");
            entity.HasIndex(r => r.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(r => new { r.SupplierId, r.Status });
            entity.HasOne(r => r.Supplier).WithMany()
                .HasForeignKey(r => r.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(r => r.Lines).WithOne(l => l.PurchaseReturn)
                .HasForeignKey(l => l.PurchaseReturnId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PurchaseReturnLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.SourceKind).HasMaxLength(30).IsRequired()
                .HasDefaultValue(PurchaseReturnSourceKinds.Accepted);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.Unit).HasMaxLength(30).IsRequired();
            entity.Property(l => l.ConversionFactorToBase).HasPrecision(18, 6);
            entity.Property(l => l.BaseQuantity).HasPrecision(18, 3);
            entity.Property(l => l.BaseUnitCost).HasPrecision(18, 4);
            entity.Property(l => l.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(l => l.CreditAmount).HasPrecision(18, 2);
            entity.HasIndex(l => new { l.PurchaseReturnId, l.SortOrder });
            entity.HasIndex(l => l.PurchaseReceiptLineId);
            entity.HasOne(l => l.PurchaseReceiptLine).WithMany()
                .HasForeignKey(l => l.PurchaseReceiptLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.PurchaseOrderLine).WithMany()
                .HasForeignKey(l => l.PurchaseOrderLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.PurchaseInvoiceLine).WithMany()
                .HasForeignKey(l => l.PurchaseInvoiceLineId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.Warehouse).WithMany()
                .HasForeignKey(l => l.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        // خزانه‌داری و دفتر اسناد مالی (فاز A مالی؛ سند طراحی
        // finance-reports-fa). دفتر فقط‌افزودنی است و همه‌ی ارجاع‌ها
        // Restrict‌اند؛ مانده‌ی حساب ستون ندارد و جمع ردیف‌های دفتر است.
        modelBuilder.Entity<TreasuryAccount>(entity =>
        {
            entity.HasKey(a => a.Id);
            entity.Property(a => a.Code).HasMaxLength(50).IsRequired();
            entity.HasIndex(a => a.Code).IsUnique();
            entity.Property(a => a.Name).HasMaxLength(200).IsRequired();
            entity.Property(a => a.Type).HasMaxLength(20).IsRequired()
                .HasDefaultValue(TreasuryAccountTypes.Cash);
            entity.Property(a => a.BankName).HasMaxLength(100);
            entity.Property(a => a.AccountNumber).HasMaxLength(50);
            entity.Property(a => a.Iban).HasMaxLength(50);
            entity.Property(a => a.CardNumber).HasMaxLength(30);
            entity.Property(a => a.Notes).HasMaxLength(1000);
            entity.Property(a => a.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(a => a.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            // دقیقاً یک حساب پیش‌فرض در سطح دیتابیس.
            entity.HasIndex(a => a.BranchId);
            entity.HasOne(a => a.Branch).WithMany()
                .HasForeignKey(a => a.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
            // دقیقاً یک حساب پیش‌فرض در هر شعبه.
            entity.HasIndex(a => new { a.BranchId, a.IsDefault }).IsUnique()
                .HasFilter("\"IsDefault\"");
            entity.HasData(FinanceSeed.TreasuryAccounts);
        });

        modelBuilder.Entity<FinanceCategory>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Kind).HasMaxLength(20).IsRequired();
            entity.Property(c => c.Name).HasMaxLength(150).IsRequired();
            entity.HasIndex(c => new { c.Kind, c.Name }).IsUnique();
            entity.Property(c => c.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(c => c.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasData(FinanceSeed.Categories);
        });

        modelBuilder.Entity<FinancialDocument>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.DocumentNumber).HasMaxLength(30)
                .IsRequired();
            entity.HasIndex(d => d.DocumentNumber).IsUnique()
                .HasFilter("\"DocumentNumber\" <> ''");
            entity.Property(d => d.Type).HasMaxLength(30).IsRequired();
            entity.Property(d => d.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(FinancialDocumentStatuses.Finalized);
            entity.Property(d => d.Amount).HasPrecision(18, 2);
            entity.Property(d => d.Reference).HasMaxLength(200);
            entity.Property(d => d.Notes).HasMaxLength(1000);
            entity.Property(d => d.ReversalReason).HasMaxLength(500);
            entity.Property(d => d.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(d => d.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(d => new { d.TreasuryAccountId, d.DocumentDate });
            entity.HasIndex(d => new { d.Type, d.Status });
            entity.HasOne(d => d.TreasuryAccount).WithMany()
                .HasForeignKey(d => d.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.CounterTreasuryAccount).WithMany()
                .HasForeignKey(d => d.CounterTreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.FinanceCategory).WithMany()
                .HasForeignKey(d => d.FinanceCategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.ReversesDocument).WithMany()
                .HasForeignKey(d => d.ReversesDocumentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(d => d.Entries).WithOne(e => e.FinancialDocument)
                .HasForeignKey(e => e.FinancialDocumentId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<FinancialEntry>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.EntryType).HasMaxLength(40).IsRequired();
            entity.Property(e => e.SourceType).HasMaxLength(40).IsRequired();
            entity.Property(e => e.SourceDocumentNumber).HasMaxLength(30)
                .IsRequired();
            entity.Property(e => e.Amount).HasPrecision(18, 2);
            entity.Property(e => e.BalanceAfter).HasPrecision(18, 2);
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.HasIndex(e => new { e.TreasuryAccountId, e.Id });
            entity.HasIndex(e => new { e.EntryDate, e.EntryType });
            // یک سند مبدأ برای هر حساب و نوع ردیف فقط یک ردیف می‌سازد؛
            // ثبت دوبل ردیف در سطح دیتابیس بسته است.
            entity.HasIndex(e => new
                {
                    e.SourceType, e.SourceId, e.EntryType,
                    e.TreasuryAccountId
                }).IsUnique();
            entity.HasOne(e => e.TreasuryAccount).WithMany()
                .HasForeignKey(e => e.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.FinanceCategory).WithMany()
                .HasForeignKey(e => e.FinanceCategoryId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Customer).WithMany()
                .HasForeignKey(e => e.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(e => e.Supplier).WithMany()
                .HasForeignKey(e => e.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // چک دریافتی/پرداختی (فاز B مالی؛ سند طراحی finance-reports-fa
        // بخش ۴). هر سند دریافت/پرداخت حداکثر یک چک دارد و ردیف دفتر
        // فقط هنگام وصول/پاس‌شدن ساخته می‌شود.
        modelBuilder.Entity<Cheque>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Direction).HasMaxLength(20).IsRequired();
            entity.Property(c => c.Status).HasMaxLength(20).IsRequired()
                .HasDefaultValue(ChequeStatuses.Received);
            entity.Property(c => c.ChequeNumber).HasMaxLength(50)
                .IsRequired();
            entity.Property(c => c.BankName).HasMaxLength(100).IsRequired();
            entity.Property(c => c.Amount).HasPrecision(18, 2);
            entity.Property(c => c.Notes).HasMaxLength(1000);
            entity.Property(c => c.BounceReason).HasMaxLength(500);
            entity.Property(c => c.DepositIdempotencyKey).HasMaxLength(100);
            entity.Property(c => c.ClearIdempotencyKey).HasMaxLength(100);
            entity.Property(c => c.BounceIdempotencyKey).HasMaxLength(100);
            entity.HasIndex(c => new { c.Status, c.DueDate });
            entity.HasIndex(c => new { c.Direction, c.Status, c.DueDate });
            entity.HasIndex(c => c.CustomerPaymentId).IsUnique()
                .HasFilter("\"CustomerPaymentId\" IS NOT NULL");
            entity.HasIndex(c => c.SupplierPaymentId).IsUnique()
                .HasFilter("\"SupplierPaymentId\" IS NOT NULL");
            entity.HasOne(c => c.Customer).WithMany()
                .HasForeignKey(c => c.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Supplier).WithMany()
                .HasForeignKey(c => c.SupplierId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.CustomerPayment).WithMany()
                .HasForeignKey(c => c.CustomerPaymentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.SupplierPayment).WithMany()
                .HasForeignKey(c => c.SupplierPaymentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.TreasuryAccount).WithMany()
                .HasForeignKey(c => c.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        // توزیع و ناوگان فاز A (سند طراحی distribution-fleet-fa بخش ۲):
        // خودرو با انبار در راه اختصاصی، راننده با اتصال اختیاری یکتا به
        // کاربر و مسیر توزیع. همه‌ی ارجاع‌ها Restrict‌اند تا سابقه‌ی
        // بارگیری/تحویل با حذف داده‌ی پایه از بین نرود.
        modelBuilder.Entity<Vehicle>(entity =>
        {
            entity.HasKey(v => v.Id);
            entity.Property(v => v.PlateNumber).HasMaxLength(30).IsRequired();
            entity.Property(v => v.PlateNormalized).HasMaxLength(30).IsRequired();
            entity.Property(v => v.Type).HasMaxLength(20).IsRequired()
                .HasDefaultValue(VehicleTypes.Pickup);
            entity.Property(v => v.CapacityWeightKg).HasPrecision(18, 3);
            entity.Property(v => v.CapacityVolumeM3).HasPrecision(18, 3);
            entity.Property(v => v.Status).HasMaxLength(20).IsRequired()
                .HasDefaultValue(VehicleStatuses.Active);
            entity.Property(v => v.Notes).HasMaxLength(1000);
            entity.Property(v => v.IdempotencyKey).HasMaxLength(100);
            // پلاک نرمال‌شده در کل سامانه یکتاست؛ یک خودرو دوبار ثبت نمی‌شود.
            entity.HasIndex(v => v.PlateNormalized).IsUnique();
            // هر انبار در راه حداکثر خودروی یک خودرو است.
            entity.HasIndex(v => v.WarehouseId).IsUnique();
            entity.HasIndex(v => v.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(v => v.Status);
            entity.HasOne(v => v.Branch).WithMany()
                .HasForeignKey(v => v.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(v => v.Warehouse).WithMany()
                .HasForeignKey(v => v.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Driver>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.FullName).HasMaxLength(200).IsRequired();
            entity.Property(d => d.Phone).HasMaxLength(30).IsRequired();
            entity.Property(d => d.LicenseNumber).HasMaxLength(50);
            entity.Property(d => d.LicenseType).HasMaxLength(50);
            entity.Property(d => d.Notes).HasMaxLength(1000);
            entity.Property(d => d.IdempotencyKey).HasMaxLength(100);
            // یک حساب کاربری حداکثر به یک راننده وصل است.
            entity.HasIndex(d => d.UserId)
                .IsUnique()
                .HasFilter("\"UserId\" IS NOT NULL");
            entity.HasIndex(d => d.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(d => d.IsActive);
            entity.HasOne(d => d.Branch).WithMany()
                .HasForeignKey(d => d.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.User).WithMany()
                .HasForeignKey(d => d.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DistributionRoute>(entity =>
        {
            entity.HasKey(r => r.Id);
            entity.Property(r => r.Code).HasMaxLength(50).IsRequired();
            entity.Property(r => r.Name).HasMaxLength(200).IsRequired();
            entity.Property(r => r.City).HasMaxLength(100);
            entity.Property(r => r.Area).HasMaxLength(200);
            entity.Property(r => r.Description).HasMaxLength(500);
            entity.Property(r => r.CenterLatitude).HasPrecision(9, 6);
            entity.Property(r => r.CenterLongitude).HasPrecision(9, 6);
            entity.Property(r => r.IdempotencyKey).HasMaxLength(100);
            // کد مسیر در هر شعبه یکتاست.
            entity.HasIndex(r => new { r.BranchId, r.Code }).IsUnique();
            entity.HasIndex(r => r.IdempotencyKey)
                .IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(r => r.IsActive);
            entity.HasOne(r => r.Branch).WithMany()
                .HasForeignKey(r => r.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        // سفر توزیع، توقف و وصول راننده (فاز B توزیع؛ سند طراحی
        // distribution-fleet-fa بخش‌های ۴ تا ۶). همه‌ی ارجاع‌ها
        // Restrict‌اند؛ یک سفارش حداکثر روی یک توقف فعال است و این
        // قاعده در سطح دیتابیس هم بسته شده است.
        modelBuilder.Entity<Product>(entity =>
        {
            entity.Property(p => p.WeightKgPerUnit).HasPrecision(18, 3);
            entity.Property(p => p.VolumeM3PerUnit).HasPrecision(18, 6);
        });

        modelBuilder.Entity<DistributionTrip>(entity =>
        {
            entity.HasKey(t => t.Id);
            entity.Property(t => t.TripNumber).HasMaxLength(30).IsRequired();
            entity.Property(t => t.Status).HasMaxLength(20).IsRequired()
                .HasDefaultValue(TripStatuses.Planned);
            entity.Property(t => t.Notes).HasMaxLength(1000);
            entity.Property(t => t.CancelReason).HasMaxLength(500);
            entity.Property(t => t.DistanceKm).HasPrecision(18, 2);
            entity.Property(t => t.ClosingNotes).HasMaxLength(1000);
            entity.Property(t => t.CloseIdempotencyKey).HasMaxLength(100);
            entity.HasIndex(t => t.CloseIdempotencyKey).IsUnique()
                .HasFilter("\"CloseIdempotencyKey\" IS NOT NULL");
            entity.Property(t => t.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(t => t.TripNumber).IsUnique()
                .HasFilter("\"TripNumber\" <> ''");
            entity.HasIndex(t => t.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(t => new { t.TripDate, t.Status });
            entity.HasIndex(t => new { t.DriverId, t.Status });
            entity.HasIndex(t => new { t.VehicleId, t.Status });
            entity.HasOne(t => t.Branch).WithMany()
                .HasForeignKey(t => t.BranchId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.Vehicle).WithMany()
                .HasForeignKey(t => t.VehicleId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.Driver).WithMany()
                .HasForeignKey(t => t.DriverId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(t => t.Route).WithMany()
                .HasForeignKey(t => t.RouteId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(t => t.Stops).WithOne(st => st.DistributionTrip)
                .HasForeignKey(st => st.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TripStop>(entity =>
        {
            entity.HasKey(st => st.Id);
            entity.Property(st => st.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(TripStopStatuses.Pending);
            entity.Property(st => st.FailureReason).HasMaxLength(500);
            entity.Property(st => st.ReceiverName).HasMaxLength(200);
            entity.Property(st => st.DeliveryNotes).HasMaxLength(1000);
            entity.Property(st => st.Notes).HasMaxLength(1000);
            entity.HasIndex(st => new { st.DistributionTripId, st.Sequence });
            entity.HasIndex(st => new { st.DistributionTripId, st.SalesOrderId })
                .IsUnique();
            // یک سفارش هم‌زمان روی دو سفر فعال نمی‌رود: توقف فعال
            // (در انتظار/بارگیری‌شده) برای هر سفارش یکتاست؛ پس از
            // تحویل/ناموفق‌شدن، سفارش می‌تواند روی سفر تازه برود.
            entity.HasIndex(st => st.SalesOrderId).IsUnique()
                .HasFilter("\"Status\" IN ('Pending', 'PartiallyLoaded', 'Loaded')");
            entity.HasOne(st => st.SalesOrder).WithMany()
                .HasForeignKey(st => st.SalesOrderId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(st => st.Customer).WithMany()
                .HasForeignKey(st => st.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DriverCollection>(entity =>
        {
            entity.HasKey(c => c.Id);
            entity.Property(c => c.CollectionNumber).HasMaxLength(30)
                .IsRequired();
            entity.Property(c => c.Amount).HasPrecision(18, 2);
            entity.Property(c => c.Method).HasMaxLength(20).IsRequired()
                .HasDefaultValue(PaymentMethods.Cash);
            entity.Property(c => c.Status).HasMaxLength(30).IsRequired()
                .HasDefaultValue(DriverCollectionStatuses.PendingHandover);
            entity.Property(c => c.Notes).HasMaxLength(1000);
            entity.Property(c => c.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(c => c.CollectionNumber).IsUnique()
                .HasFilter("\"CollectionNumber\" <> ''");
            entity.HasIndex(c => c.CustomerPaymentId).IsUnique();
            entity.HasIndex(c => c.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(c => new { c.DriverId, c.Status });
            entity.HasIndex(c => new { c.DistributionTripId, c.Status });
            entity.HasOne(c => c.DistributionTrip).WithMany()
                .HasForeignKey(c => c.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.TripStop).WithMany()
                .HasForeignKey(c => c.TripStopId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Driver).WithMany()
                .HasForeignKey(c => c.DriverId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.Customer).WithMany()
                .HasForeignKey(c => c.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.CustomerPayment).WithMany()
                .HasForeignKey(c => c.CustomerPaymentId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(c => c.TreasuryAccount).WithMany()
                .HasForeignKey(c => c.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // بستن سفر و تسویه (فاز C توزیع): سند تعیین‌تکلیف موجودی خودرو
        // و سند تحویل وجه راننده به خزانه؛ هر دو فقط‌افزودنی و ضدتکرار.
        modelBuilder.Entity<TripStockDisposition>(entity =>
        {
            entity.HasKey(d => d.Id);
            entity.Property(d => d.DocumentNumber).HasMaxLength(30)
                .IsRequired();
            entity.Property(d => d.Type).HasMaxLength(30).IsRequired();
            entity.Property(d => d.Reason).HasMaxLength(1000);
            entity.Property(d => d.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(d => d.DocumentNumber).IsUnique()
                .HasFilter("\"DocumentNumber\" <> ''");
            entity.HasIndex(d => d.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(d => new { d.DistributionTripId, d.Type });
            entity.HasOne(d => d.DistributionTrip).WithMany()
                .HasForeignKey(d => d.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(d => d.Lines)
                .WithOne(l => l.TripStockDisposition)
                .HasForeignKey(l => l.TripStockDispositionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<TripStockDispositionLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Quantity).HasPrecision(18, 3);
            entity.Property(l => l.Destination).HasMaxLength(20)
                .IsRequired();
            entity.HasOne(l => l.Product).WithMany()
                .HasForeignKey(l => l.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.StockBatch).WithMany()
                .HasForeignKey(l => l.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.DestinationWarehouse).WithMany()
                .HasForeignKey(l => l.DestinationWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DriverHandover>(entity =>
        {
            entity.HasKey(h => h.Id);
            entity.Property(h => h.HandoverNumber).HasMaxLength(30)
                .IsRequired();
            entity.Property(h => h.ExpectedCashCardAmount)
                .HasPrecision(18, 2);
            entity.Property(h => h.ActualAmount).HasPrecision(18, 2);
            entity.Property(h => h.VarianceAmount).HasPrecision(18, 2);
            entity.Property(h => h.ChequeAmount).HasPrecision(18, 2);
            entity.Property(h => h.VarianceReason).HasMaxLength(1000);
            entity.Property(h => h.Notes).HasMaxLength(1000);
            entity.Property(h => h.IdempotencyKey).HasMaxLength(100);
            entity.HasIndex(h => h.HandoverNumber).IsUnique()
                .HasFilter("\"HandoverNumber\" <> ''");
            entity.HasIndex(h => h.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(h => new { h.DistributionTripId, h.DriverId });
            entity.HasOne(h => h.DistributionTrip).WithMany()
                .HasForeignKey(h => h.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(h => h.Driver).WithMany()
                .HasForeignKey(h => h.DriverId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(h => h.TreasuryAccount).WithMany()
                .HasForeignKey(h => h.TreasuryAccountId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(h => h.Lines).WithOne(l => l.DriverHandover)
                .HasForeignKey(l => l.DriverHandoverId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<DriverHandoverLine>(entity =>
        {
            entity.HasKey(l => l.Id);
            entity.Property(l => l.Amount).HasPrecision(18, 2);
            entity.Property(l => l.Method).HasMaxLength(20).IsRequired();
            // هر وصول راننده حداکثر در یک سند تحویل وجه می‌آید.
            entity.HasIndex(l => l.DriverCollectionId).IsUnique();
            entity.HasOne(l => l.DriverCollection).WithMany()
                .HasForeignKey(l => l.DriverCollectionId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // ارجاع سفر روی اسناد موجود (فاز B): بارگیری، تحویل، مرجوعی و
        // دریافت وصول راننده به سفر/توقف وصل می‌شوند، بدون سند موازی.
        modelBuilder.Entity<SalesLoading>(entity =>
        {
            entity.HasIndex(l => l.DistributionTripId);
            entity.HasOne(l => l.DistributionTrip).WithMany()
                .HasForeignKey(l => l.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(l => l.TripStop).WithMany()
                .HasForeignKey(l => l.TripStopId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesDelivery>(entity =>
        {
            entity.HasIndex(d => d.DistributionTripId);
            entity.HasOne(d => d.DistributionTrip).WithMany()
                .HasForeignKey(d => d.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(d => d.TripStop).WithMany()
                .HasForeignKey(d => d.TripStopId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<SalesReturn>(entity =>
        {
            entity.HasIndex(r => r.DistributionTripId);
            entity.HasOne(r => r.DistributionTrip).WithMany()
                .HasForeignKey(r => r.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.TripStop).WithMany()
                .HasForeignKey(r => r.TripStopId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(r => r.VehicleWarehouse).WithMany()
                .HasForeignKey(r => r.VehicleWarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CustomerPayment>(entity =>
        {
            entity.HasIndex(p => new { p.DriverId, p.IsPendingTreasuryHandover });
            entity.HasIndex(p => p.DistributionTripId);
            entity.HasOne(p => p.DistributionTrip).WithMany()
                .HasForeignKey(p => p.DistributionTripId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(p => p.Driver).WithMany()
                .HasForeignKey(p => p.DriverId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        modelBuilder.Entity<PosShift>(entity =>
        {
            entity.HasIndex(x => x.Number).IsUnique();
            entity.HasIndex(x => new { x.CashierUserId, x.Status });
            entity.Property(x => x.OpeningCash).HasPrecision(18, 2);
            entity.Property(x => x.CountedCash).HasPrecision(18, 2);
            entity.Property(x => x.ExpectedCash).HasPrecision(18, 2);
            entity.Property(x => x.CashDifference).HasPrecision(18, 2);
            entity.HasOne(x => x.Warehouse).WithMany()
                .HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PosSale>(entity =>
        {
            entity.HasIndex(x => x.Number).IsUnique();
            entity.HasIndex(x => x.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            entity.HasIndex(x => new { x.ShiftId, x.CreatedAt });
            entity.HasIndex(x => new { x.OriginalSaleId, x.Kind });
            // گزارش روزانه‌ی صندوق: بازه‌ی روز + انبارهای شعبه.
            entity.HasIndex(x => new { x.CreatedAt, x.WarehouseId });
            entity.Property(x => x.DiscountReason).HasMaxLength(500);
            entity.Property(x => x.Reason).HasMaxLength(500);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(100);
            foreach (var name in new[] { "Subtotal", "DiscountAmount", "TaxAmount", "Total", "CashAmount", "CardAmount", "ChangeAmount" })
                entity.Property(name).HasPrecision(18, 2);
            entity.HasOne(x => x.Shift).WithMany()
                .HasForeignKey(x => x.ShiftId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PosSaleLine>(entity =>
        {
            entity.Property(x => x.Quantity).HasPrecision(18, 3);
            entity.Property(x => x.UnitPrice).HasPrecision(18, 2);
            entity.Property(x => x.LineTotal).HasPrecision(18, 2);
            entity.HasOne(x => x.PosSale).WithMany(x => x.Lines)
                .HasForeignKey(x => x.PosSaleId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Product).WithMany()
                .HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<ShelfSlot>(entity =>
        {
            entity.HasIndex(x => new { x.WarehouseId, x.Code }).IsUnique();
            entity.Property(x => x.Capacity).HasPrecision(18, 3);
            entity.Property(x => x.LowThreshold).HasPrecision(18, 3);
            entity.HasOne(x => x.Warehouse).WithMany()
                .HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Product).WithMany()
                .HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<VisualCountSession>(entity =>
        {
            entity.HasIndex(x => x.Number).IsUnique();
            entity.HasOne(x => x.Warehouse).WithMany()
                .HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<VisualCountLine>(entity =>
        {
            entity.HasIndex(x => new { x.VisualCountSessionId, x.ShelfSlotId }).IsUnique();
            entity.Property(x => x.Capacity).HasPrecision(18, 3);
            entity.Property(x => x.ExpectedQuantity).HasPrecision(18, 3);
            entity.Property(x => x.ObservedQuantity).HasPrecision(18, 3);
            entity.Ignore(x => x.Variance);
            entity.HasOne(x => x.VisualCountSession).WithMany(x => x.Lines)
                .HasForeignKey(x => x.VisualCountSessionId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.ShelfSlot).WithMany()
                .HasForeignKey(x => x.ShelfSlotId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.Product).WithMany()
                .HasForeignKey(x => x.ProductId).OnDelete(DeleteBehavior.Restrict);
        });

        // انبارگردانی دوره‌ای: عکس موجودی + شمارش + گردش اصلاحی هنگام
        // تأیید؛ جلسه و خط‌هایش سند هستند و حذف فیزیکی ندارند.
        modelBuilder.Entity<StocktakeSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.Number).IsUnique()
                .HasFilter("\"Number\" <> ''");
            entity.HasIndex(x => new { x.WarehouseId, x.Status });
            entity.Property(x => x.Number).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.Note).HasMaxLength(1000);
            entity.Property(x => x.DecisionReason).HasMaxLength(1000);
            entity.HasOne(x => x.Warehouse).WithMany()
                .HasForeignKey(x => x.WarehouseId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasMany(x => x.Lines).WithOne(l => l.StocktakeSession)
                .HasForeignKey(l => l.StocktakeSessionId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<StocktakeLine>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new
            {
                x.StocktakeSessionId, x.ProductId, x.StockBatchId
            }).IsUnique();
            entity.Property(x => x.ProductCode).HasMaxLength(50).IsRequired();
            entity.Property(x => x.ProductName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.BatchCode).HasMaxLength(100);
            entity.Property(x => x.ExpectedQuantity).HasPrecision(18, 3);
            entity.Property(x => x.CountedQuantity).HasPrecision(18, 3);
            entity.Property(x => x.Note).HasMaxLength(500);
            entity.Ignore(x => x.Variance);
            entity.HasOne(x => x.Product).WithMany()
                .HasForeignKey(x => x.ProductId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(x => x.StockBatch).WithMany()
                .HasForeignKey(x => x.StockBatchId)
                .OnDelete(DeleteBehavior.Restrict);
        });


        // حسابداری/حقوق/مودیان (اصلاح ممیزی B): یکتایی‌ها در خود دیتابیس
        // اجبار می‌شوند تا مسابقه‌ی دو درخواست سند یا اجرای تکراری نسازد.
        modelBuilder.Entity<ChartAccount>(entity =>
        {
            entity.HasIndex(x => x.Code).IsUnique();
            entity.Property(x => x.Code).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Name).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Type).HasMaxLength(20).IsRequired();
        });
        modelBuilder.Entity<AccountingPeriod>(entity =>
        {
            entity.HasIndex(x => x.Name).IsUnique();
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();
        });
        modelBuilder.Entity<JournalEntry>(entity =>
        {
            entity.HasIndex(x => x.Number).IsUnique()
                .HasFilter("\"Number\" <> ''");
            entity.HasIndex(x => x.IdempotencyKey).IsUnique()
                .HasFilter("\"IdempotencyKey\" IS NOT NULL");
            // یک سند خودکار برای هر سند واقعی؛ سند دستی SourceId ندارد.
            entity.HasIndex(x => new { x.SourceType, x.SourceId }).IsUnique()
                .HasFilter("\"SourceId\" IS NOT NULL");
            // تراز و گزارش حسابداری در بازه‌ی تاریخ سند.
            entity.HasIndex(x => new { x.Date, x.Status });
            entity.Property(x => x.Number).HasMaxLength(30).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(500).IsRequired();
            entity.Property(x => x.SourceType).HasMaxLength(50).IsRequired();
            entity.Property(x => x.SourceId).HasMaxLength(50);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.HasMany(x => x.Lines).WithOne(l => l.JournalEntry)
                .HasForeignKey(l => l.JournalEntryId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<JournalLine>(entity =>
        {
            entity.Property(x => x.Debit).HasPrecision(18, 2);
            entity.Property(x => x.Credit).HasPrecision(18, 2);
            entity.Property(x => x.Description).HasMaxLength(500);
            entity.HasOne(x => x.ChartAccount).WithMany()
                .HasForeignKey(x => x.ChartAccountId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Employee>(entity =>
        {
            entity.HasIndex(x => x.Code).IsUnique();
            entity.Property(x => x.Code).HasMaxLength(50).IsRequired();
            entity.Property(x => x.FullName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.BaseSalary).HasPrecision(18, 2);
        });
        modelBuilder.Entity<Attendance>(entity =>
        {
            entity.HasIndex(x => new { x.EmployeeId, x.Date }).IsUnique();
            entity.Property(x => x.Hours).HasPrecision(9, 2);
            entity.Property(x => x.OvertimeHours).HasPrecision(9, 2);
            entity.HasOne<Employee>().WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PayrollRun>(entity =>
        {
            // یک اجرا برای هر دوره: هم نام دوره، هم بازه‌ی واقعی آن
            // (اجراهای قدیمی بدون بازه از ایندکس بازه بیرون‌اند).
            entity.HasIndex(x => x.PeriodName).IsUnique();
            entity.HasIndex(x => new { x.PeriodFrom, x.PeriodTo }).IsUnique()
                .HasFilter("\"PeriodFrom\" <> '0001-01-01'");
            entity.Property(x => x.PeriodName).HasMaxLength(100).IsRequired();
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.Property(x => x.TotalGross).HasPrecision(18, 2);
            entity.Property(x => x.TotalDeductions).HasPrecision(18, 2);
            entity.Property(x => x.TotalNet).HasPrecision(18, 2);
            entity.Property(x => x.TotalEmployerInsurance).HasPrecision(18, 2);
            entity.Property(x => x.InsuranceRatePercent).HasPrecision(9, 4);
            entity.Property(x => x.EmployerInsuranceRatePercent).HasPrecision(9, 4);
            entity.Property(x => x.TaxExemptThreshold).HasPrecision(18, 2);
            entity.Property(x => x.TaxRatePercent).HasPrecision(9, 4);
            entity.Property(x => x.OvertimeMultiplier).HasPrecision(9, 4);
            entity.Property(x => x.StandardMonthlyHours).HasPrecision(9, 2);
            entity.HasMany(x => x.Payslips).WithOne(p => p.PayrollRun)
                .HasForeignKey(p => p.PayrollRunId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Payslip>(entity =>
        {
            entity.HasIndex(x => new { x.PayrollRunId, x.EmployeeId }).IsUnique();
            entity.Property(x => x.Gross).HasPrecision(18, 2);
            entity.Property(x => x.Insurance).HasPrecision(18, 2);
            entity.Property(x => x.EmployerInsurance).HasPrecision(18, 2);
            entity.Property(x => x.Tax).HasPrecision(18, 2);
            entity.Property(x => x.OtherDeductions).HasPrecision(18, 2);
            entity.Property(x => x.Net).HasPrecision(18, 2);
            entity.HasOne<Employee>().WithMany()
                .HasForeignKey(x => x.EmployeeId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<EInvoice>(entity =>
        {
            // یک صورتحساب الکترونیکی برای هر فاکتور فروش واقعی.
            entity.HasIndex(x => x.SalesInvoiceId).IsUnique()
                .HasFilter("\"SalesInvoiceId\" IS NOT NULL");
            entity.Property(x => x.BuyerName).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Subtotal).HasPrecision(18, 2);
            entity.Property(x => x.TaxAmount).HasPrecision(18, 2);
            entity.Property(x => x.Total).HasPrecision(18, 2);
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
            entity.HasOne<SalesInvoice>().WithMany()
                .HasForeignKey(x => x.SalesInvoiceId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<DriverLocation>(entity =>
        {
            // مسیر سفر به ترتیب زمان و پاک‌سازی موقعیت‌های قدیمی.
            entity.HasIndex(x => new { x.DistributionTripId, x.RecordedAt });
            entity.HasIndex(x => x.RecordedAt);
            entity.Property(x => x.Latitude).HasPrecision(12, 8);
            entity.Property(x => x.Longitude).HasPrecision(12, 8);
        });
        modelBuilder.Entity<AiCountSuggestion>(entity =>
        {
            entity.Property(x => x.Confidence).HasPrecision(9, 4);
            entity.Property(x => x.Status).HasMaxLength(20).IsRequired();
        });

        // ایزولاسیون شعبه‌ای (یافته‌ی High ممیزی AppSec): فیلتر سراسری
        // روی همه‌ی اسناد سفارش/خرید/خزانه و طرف‌های حساب. مدیر سیستم
        // و کاربر بدون شعبه (BranchScopeId خالی) همه را می‌بینند.
        modelBuilder.Entity<Warehouse>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<Customer>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<Supplier>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<Vehicle>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<Driver>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<DistributionRoute>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<DistributionTrip>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<TreasuryAccount>().HasQueryFilter(
            e => BranchScopeId == null || e.BranchId == BranchScopeId);
        modelBuilder.Entity<SalesOrder>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Warehouse!.BranchId == BranchScopeId);
        modelBuilder.Entity<PurchaseOrder>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Warehouse!.BranchId == BranchScopeId);
        modelBuilder.Entity<PurchaseReceipt>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Warehouse!.BranchId == BranchScopeId);
        modelBuilder.Entity<PosShift>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Warehouse!.BranchId == BranchScopeId);
        modelBuilder.Entity<ShelfSlot>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Warehouse!.BranchId == BranchScopeId);
        modelBuilder.Entity<StocktakeSession>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Warehouse!.BranchId == BranchScopeId);
        modelBuilder.Entity<SalesInvoice>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Customer!.BranchId == BranchScopeId);
        modelBuilder.Entity<SalesReturn>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Customer!.BranchId == BranchScopeId);
        modelBuilder.Entity<CustomerPayment>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Customer!.BranchId == BranchScopeId);
        modelBuilder.Entity<PurchaseInvoice>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Supplier!.BranchId == BranchScopeId);
        modelBuilder.Entity<SupplierPayment>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Supplier!.BranchId == BranchScopeId);
        modelBuilder.Entity<PurchaseReturn>().HasQueryFilter(
            e => BranchScopeId == null
                || e.Supplier!.BranchId == BranchScopeId);
        modelBuilder.Entity<FinancialDocument>().HasQueryFilter(
            e => BranchScopeId == null
                || e.TreasuryAccount!.BranchId == BranchScopeId);
        modelBuilder.Entity<FinancialEntry>().HasQueryFilter(
            e => BranchScopeId == null
                || e.TreasuryAccount!.BranchId == BranchScopeId);
        modelBuilder.Entity<Cheque>().HasQueryFilter(
            e => BranchScopeId == null
                || ((e.CustomerId == null
                        || e.Customer!.BranchId == BranchScopeId)
                    && (e.SupplierId == null
                        || e.Supplier!.BranchId == BranchScopeId)));

    }
}
