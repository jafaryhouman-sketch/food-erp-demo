using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Haseb.Api.Migrations
{
    /// <summary>
    /// فاز D کارایی: فقط ایندکس روی مسیرهای داغ (فهرست صندوق، هشدار
    /// انقضا، گزارش‌های بازه‌ای، گزارش روزانه‌ی صندوق، تراز حسابداری،
    /// مسیر GPS). هیچ داده‌ای تغییر نمی‌کند؛ روی جدول بزرگ ساخت ایندکس
    /// مدتی قفل نوشتن می‌گیرد، پس استقرار را در ساعت کم‌ترافیک انجام
    /// دهید و پیش از آن پشتیبان بگیرید.
    /// </summary>
    public partial class PerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SalesOrders_WarehouseId",
                table: "SalesOrders");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_CreatedAt",
                table: "StockMovements",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_StockMovements_WarehouseId_CreatedAt",
                table: "StockMovements",
                columns: new[] { "WarehouseId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_StockBatches_ExpiryDate",
                table: "StockBatches",
                column: "ExpiryDate",
                filter: "\"ExpiryDate\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SalesOrders_WarehouseId_Status",
                table: "SalesOrders",
                columns: new[] { "WarehouseId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_DueDate",
                table: "SalesInvoices",
                column: "DueDate");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoices_IssuedAt",
                table: "SalesInvoices",
                column: "IssuedAt");

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseInvoices_IssueDate",
                table: "PurchaseInvoices",
                column: "IssueDate");

            migrationBuilder.CreateIndex(
                name: "IX_Products_IsActive_Name",
                table: "Products",
                columns: new[] { "IsActive", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_PosSales_CreatedAt_WarehouseId",
                table: "PosSales",
                columns: new[] { "CreatedAt", "WarehouseId" });

            migrationBuilder.CreateIndex(
                name: "IX_JournalEntries_Date_Status",
                table: "JournalEntries",
                columns: new[] { "Date", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverLocations_DistributionTripId_RecordedAt",
                table: "DriverLocations",
                columns: new[] { "DistributionTripId", "RecordedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverLocations_RecordedAt",
                table: "DriverLocations",
                column: "RecordedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StockMovements_CreatedAt",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_StockMovements_WarehouseId_CreatedAt",
                table: "StockMovements");

            migrationBuilder.DropIndex(
                name: "IX_StockBatches_ExpiryDate",
                table: "StockBatches");

            migrationBuilder.DropIndex(
                name: "IX_SalesOrders_WarehouseId_Status",
                table: "SalesOrders");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoices_DueDate",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoices_IssuedAt",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseInvoices_IssueDate",
                table: "PurchaseInvoices");

            migrationBuilder.DropIndex(
                name: "IX_Products_IsActive_Name",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_PosSales_CreatedAt_WarehouseId",
                table: "PosSales");

            migrationBuilder.DropIndex(
                name: "IX_JournalEntries_Date_Status",
                table: "JournalEntries");

            migrationBuilder.DropIndex(
                name: "IX_DriverLocations_DistributionTripId_RecordedAt",
                table: "DriverLocations");

            migrationBuilder.DropIndex(
                name: "IX_DriverLocations_RecordedAt",
                table: "DriverLocations");

            migrationBuilder.CreateIndex(
                name: "IX_SalesOrders_WarehouseId",
                table: "SalesOrders",
                column: "WarehouseId");
        }
    }
}
