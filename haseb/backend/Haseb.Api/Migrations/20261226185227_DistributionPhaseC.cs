using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class DistributionPhaseC : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CloseIdempotencyKey",
                table: "DistributionTrips",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ClosedAt",
                table: "DistributionTrips",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ClosedByUserId",
                table: "DistributionTrips",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClosingNotes",
                table: "DistributionTrips",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DistanceKm",
                table: "DistributionTrips",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "FuelExpenseDocumentId",
                table: "DistributionTrips",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "DriverHandovers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    HandoverNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DistributionTripId = table.Column<int>(type: "integer", nullable: false),
                    DriverId = table.Column<int>(type: "integer", nullable: false),
                    TreasuryAccountId = table.Column<int>(type: "integer", nullable: true),
                    ExpectedCashCardAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    ActualAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    VarianceAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    VarianceReason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ChequeAmount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    VarianceExpenseDocumentId = table.Column<int>(type: "integer", nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverHandovers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DriverHandovers_DistributionTrips_DistributionTripId",
                        column: x => x.DistributionTripId,
                        principalTable: "DistributionTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverHandovers_Drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverHandovers_TreasuryAccounts_TreasuryAccountId",
                        column: x => x.TreasuryAccountId,
                        principalTable: "TreasuryAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TripStockDispositions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DocumentNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DistributionTripId = table.Column<int>(type: "integer", nullable: false),
                    Type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Reason = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ApprovedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TripStockDispositions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TripStockDispositions_DistributionTrips_DistributionTripId",
                        column: x => x.DistributionTripId,
                        principalTable: "DistributionTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DriverHandoverLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DriverHandoverId = table.Column<int>(type: "integer", nullable: false),
                    DriverCollectionId = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FinancialEntryId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverHandoverLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DriverHandoverLines_DriverCollections_DriverCollectionId",
                        column: x => x.DriverCollectionId,
                        principalTable: "DriverCollections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverHandoverLines_DriverHandovers_DriverHandoverId",
                        column: x => x.DriverHandoverId,
                        principalTable: "DriverHandovers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TripStockDispositionLines",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TripStockDispositionId = table.Column<int>(type: "integer", nullable: false),
                    ProductId = table.Column<int>(type: "integer", nullable: false),
                    StockBatchId = table.Column<int>(type: "integer", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    Destination = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DestinationWarehouseId = table.Column<int>(type: "integer", nullable: true),
                    OutMovementId = table.Column<int>(type: "integer", nullable: true),
                    InMovementId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TripStockDispositionLines", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TripStockDispositionLines_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TripStockDispositionLines_StockBatches_StockBatchId",
                        column: x => x.StockBatchId,
                        principalTable: "StockBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TripStockDispositionLines_TripStockDispositions_TripStockDi~",
                        column: x => x.TripStockDispositionId,
                        principalTable: "TripStockDispositions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TripStockDispositionLines_Warehouses_DestinationWarehouseId",
                        column: x => x.DestinationWarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "FinanceCategories",
                columns: new[] { "Id", "CreatedAt", "IdempotencyKey", "IsActive", "IsSystem", "Kind", "Name", "SortOrder" },
                values: new object[] { 11, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "کسری تحویل وجه راننده", 8 });

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "Id", "CategoryFa", "Code", "NameFa" },
                values: new object[,]
                {
                    { 111, "سفر توزیع", "distribution.trips.close", "برگشت موجودی خودرو و بستن و تسویه‌ی سفر" },
                    { 112, "سفر توزیع", "distribution.shortages.approve", "ثبت و تأیید کسری موجودی خودرو" },
                    { 113, "سفر توزیع", "distribution.handovers.create", "تحویل وجه و چک راننده به خزانه" },
                    { 114, "سفر توزیع", "distribution.reports.view", "گزارش عملکرد راننده و خودرو و هشدارهای توزیع" }
                });

            migrationBuilder.InsertData(
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId" },
                values: new object[,]
                {
                    { 111, 1 },
                    { 112, 1 },
                    { 113, 1 },
                    { 114, 1 },
                    { 111, 4 },
                    { 112, 4 },
                    { 111, 6 },
                    { 112, 6 },
                    { 113, 6 },
                    { 114, 6 },
                    { 113, 8 },
                    { 114, 8 },
                    { 113, 12 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_CloseIdempotencyKey",
                table: "DistributionTrips",
                column: "CloseIdempotencyKey",
                unique: true,
                filter: "\"CloseIdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandoverLines_DriverCollectionId",
                table: "DriverHandoverLines",
                column: "DriverCollectionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandoverLines_DriverHandoverId",
                table: "DriverHandoverLines",
                column: "DriverHandoverId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandovers_DistributionTripId_DriverId",
                table: "DriverHandovers",
                columns: new[] { "DistributionTripId", "DriverId" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandovers_DriverId",
                table: "DriverHandovers",
                column: "DriverId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandovers_HandoverNumber",
                table: "DriverHandovers",
                column: "HandoverNumber",
                unique: true,
                filter: "\"HandoverNumber\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandovers_IdempotencyKey",
                table: "DriverHandovers",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DriverHandovers_TreasuryAccountId",
                table: "DriverHandovers",
                column: "TreasuryAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositionLines_DestinationWarehouseId",
                table: "TripStockDispositionLines",
                column: "DestinationWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositionLines_ProductId",
                table: "TripStockDispositionLines",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositionLines_StockBatchId",
                table: "TripStockDispositionLines",
                column: "StockBatchId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositionLines_TripStockDispositionId",
                table: "TripStockDispositionLines",
                column: "TripStockDispositionId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositions_DistributionTripId_Type",
                table: "TripStockDispositions",
                columns: new[] { "DistributionTripId", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositions_DocumentNumber",
                table: "TripStockDispositions",
                column: "DocumentNumber",
                unique: true,
                filter: "\"DocumentNumber\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_TripStockDispositions_IdempotencyKey",
                table: "TripStockDispositions",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DriverHandoverLines");

            migrationBuilder.DropTable(
                name: "TripStockDispositionLines");

            migrationBuilder.DropTable(
                name: "DriverHandovers");

            migrationBuilder.DropTable(
                name: "TripStockDispositions");

            migrationBuilder.DropIndex(
                name: "IX_DistributionTrips_CloseIdempotencyKey",
                table: "DistributionTrips");

            migrationBuilder.DeleteData(
                table: "FinanceCategories",
                keyColumn: "Id",
                keyValue: 11);

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 111, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 112, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 113, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 114, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 111, 4 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 112, 4 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 111, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 112, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 113, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 114, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 113, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 114, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 113, 12 });

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 111);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 112);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 113);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 114);

            migrationBuilder.DropColumn(
                name: "CloseIdempotencyKey",
                table: "DistributionTrips");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "DistributionTrips");

            migrationBuilder.DropColumn(
                name: "ClosedByUserId",
                table: "DistributionTrips");

            migrationBuilder.DropColumn(
                name: "ClosingNotes",
                table: "DistributionTrips");

            migrationBuilder.DropColumn(
                name: "DistanceKm",
                table: "DistributionTrips");

            migrationBuilder.DropColumn(
                name: "FuelExpenseDocumentId",
                table: "DistributionTrips");
        }
    }
}
