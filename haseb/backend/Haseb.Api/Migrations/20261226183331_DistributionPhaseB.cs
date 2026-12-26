using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class DistributionPhaseB : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 24, 7 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 32, 7 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 39, 7 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 41, 7 });

            migrationBuilder.AddColumn<int>(
                name: "DistributionTripId",
                table: "SalesReturns",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TripStopId",
                table: "SalesReturns",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "VehicleWarehouseId",
                table: "SalesReturns",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DistributionTripId",
                table: "SalesLoadings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TripStopId",
                table: "SalesLoadings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DistributionTripId",
                table: "SalesDeliveries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TripStopId",
                table: "SalesDeliveries",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresRefrigeration",
                table: "Products",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "VolumeM3PerUnit",
                table: "Products",
                type: "numeric(18,6)",
                precision: 18,
                scale: 6,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeightKgPerUnit",
                table: "Products",
                type: "numeric(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DistributionTripId",
                table: "CustomerPayments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DriverId",
                table: "CustomerPayments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsPendingTreasuryHandover",
                table: "CustomerPayments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "DistributionTrips",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TripNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    BranchId = table.Column<int>(type: "integer", nullable: false),
                    TripDate = table.Column<DateOnly>(type: "date", nullable: false),
                    VehicleId = table.Column<int>(type: "integer", nullable: false),
                    DriverId = table.Column<int>(type: "integer", nullable: false),
                    RouteId = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Planned"),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    DepartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CancelReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CapacityOverrideByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DistributionTrips", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DistributionTrips_Branches_BranchId",
                        column: x => x.BranchId,
                        principalTable: "Branches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DistributionTrips_DistributionRoutes_RouteId",
                        column: x => x.RouteId,
                        principalTable: "DistributionRoutes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DistributionTrips_Drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DistributionTrips_Vehicles_VehicleId",
                        column: x => x.VehicleId,
                        principalTable: "Vehicles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TripStops",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DistributionTripId = table.Column<int>(type: "integer", nullable: false),
                    SalesOrderId = table.Column<int>(type: "integer", nullable: false),
                    CustomerId = table.Column<int>(type: "integer", nullable: false),
                    Sequence = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Pending"),
                    FailureReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReceiverName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    DeliveryNotes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FirstLoadedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    DeliveredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    FailedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TripStops", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TripStops_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TripStops_DistributionTrips_DistributionTripId",
                        column: x => x.DistributionTripId,
                        principalTable: "DistributionTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TripStops_SalesOrders_SalesOrderId",
                        column: x => x.SalesOrderId,
                        principalTable: "SalesOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "DriverCollections",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CollectionNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    DistributionTripId = table.Column<int>(type: "integer", nullable: false),
                    TripStopId = table.Column<int>(type: "integer", nullable: true),
                    DriverId = table.Column<int>(type: "integer", nullable: false),
                    CustomerId = table.Column<int>(type: "integer", nullable: false),
                    CustomerPaymentId = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    Method = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Cash"),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "PendingHandover"),
                    CollectedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    HandedOverAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    HandedOverByUserId = table.Column<int>(type: "integer", nullable: true),
                    TreasuryAccountId = table.Column<int>(type: "integer", nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DriverCollections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_DriverCollections_CustomerPayments_CustomerPaymentId",
                        column: x => x.CustomerPaymentId,
                        principalTable: "CustomerPayments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverCollections_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverCollections_DistributionTrips_DistributionTripId",
                        column: x => x.DistributionTripId,
                        principalTable: "DistributionTrips",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverCollections_Drivers_DriverId",
                        column: x => x.DriverId,
                        principalTable: "Drivers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverCollections_TreasuryAccounts_TreasuryAccountId",
                        column: x => x.TreasuryAccountId,
                        principalTable: "TreasuryAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_DriverCollections_TripStops_TripStopId",
                        column: x => x.TripStopId,
                        principalTable: "TripStops",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "Id", "CategoryFa", "Code", "NameFa" },
                values: new object[,]
                {
                    { 103, "سفر توزیع", "distribution.trips.view", "مشاهده سفرهای توزیع" },
                    { 104, "سفر توزیع", "distribution.trips.manage", "ساخت و برنامه‌ریزی سفر، انتساب سفارش و تغییر وضعیت سفر" },
                    { 105, "سفر توزیع", "distribution.trips.load", "بارگیری سفارش روی خودروی سفر" },
                    { 106, "سفر توزیع", "distribution.trips.override-capacity", "تأیید عبور از ظرفیت خودرو یا زنجیره‌ی سرد" },
                    { 107, "سفر توزیع", "distribution.my-trips.view", "مشاهده سفرهای خودم (راننده)" },
                    { 108, "سفر توزیع", "distribution.my-trips.deliver", "ثبت تحویل، تحویل ناموفق و مرجوعی در سفر خودم" },
                    { 109, "سفر توزیع", "distribution.my-trips.collect", "ثبت وصول وجه از مشتری در سفر خودم" },
                    { 110, "سفر توزیع", "distribution.collections.view", "مشاهده مانده‌ی وصول راننده‌ها" }
                });

            migrationBuilder.InsertData(
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId" },
                values: new object[,]
                {
                    { 103, 1 },
                    { 104, 1 },
                    { 105, 1 },
                    { 106, 1 },
                    { 107, 1 },
                    { 108, 1 },
                    { 109, 1 },
                    { 110, 1 },
                    { 103, 2 },
                    { 103, 4 },
                    { 105, 4 },
                    { 103, 5 },
                    { 105, 5 },
                    { 103, 6 },
                    { 104, 6 },
                    { 105, 6 },
                    { 106, 6 },
                    { 110, 6 },
                    { 107, 7 },
                    { 108, 7 },
                    { 109, 7 },
                    { 103, 8 },
                    { 110, 8 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_DistributionTripId",
                table: "SalesReturns",
                column: "DistributionTripId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_TripStopId",
                table: "SalesReturns",
                column: "TripStopId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_VehicleWarehouseId",
                table: "SalesReturns",
                column: "VehicleWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesLoadings_DistributionTripId",
                table: "SalesLoadings",
                column: "DistributionTripId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesLoadings_TripStopId",
                table: "SalesLoadings",
                column: "TripStopId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesDeliveries_DistributionTripId",
                table: "SalesDeliveries",
                column: "DistributionTripId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesDeliveries_TripStopId",
                table: "SalesDeliveries",
                column: "TripStopId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_DistributionTripId",
                table: "CustomerPayments",
                column: "DistributionTripId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_DriverId_IsPendingTreasuryHandover",
                table: "CustomerPayments",
                columns: new[] { "DriverId", "IsPendingTreasuryHandover" });

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_BranchId",
                table: "DistributionTrips",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_DriverId_Status",
                table: "DistributionTrips",
                columns: new[] { "DriverId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_IdempotencyKey",
                table: "DistributionTrips",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_RouteId",
                table: "DistributionTrips",
                column: "RouteId");

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_TripDate_Status",
                table: "DistributionTrips",
                columns: new[] { "TripDate", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_TripNumber",
                table: "DistributionTrips",
                column: "TripNumber",
                unique: true,
                filter: "\"TripNumber\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_DistributionTrips_VehicleId_Status",
                table: "DistributionTrips",
                columns: new[] { "VehicleId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_CollectionNumber",
                table: "DriverCollections",
                column: "CollectionNumber",
                unique: true,
                filter: "\"CollectionNumber\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_CustomerId",
                table: "DriverCollections",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_CustomerPaymentId",
                table: "DriverCollections",
                column: "CustomerPaymentId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_DistributionTripId_Status",
                table: "DriverCollections",
                columns: new[] { "DistributionTripId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_DriverId_Status",
                table: "DriverCollections",
                columns: new[] { "DriverId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_IdempotencyKey",
                table: "DriverCollections",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_TreasuryAccountId",
                table: "DriverCollections",
                column: "TreasuryAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_DriverCollections_TripStopId",
                table: "DriverCollections",
                column: "TripStopId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStops_CustomerId",
                table: "TripStops",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_TripStops_DistributionTripId_SalesOrderId",
                table: "TripStops",
                columns: new[] { "DistributionTripId", "SalesOrderId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TripStops_DistributionTripId_Sequence",
                table: "TripStops",
                columns: new[] { "DistributionTripId", "Sequence" });

            migrationBuilder.CreateIndex(
                name: "IX_TripStops_SalesOrderId",
                table: "TripStops",
                column: "SalesOrderId",
                unique: true,
                filter: "\"Status\" IN ('Pending', 'PartiallyLoaded', 'Loaded')");

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerPayments_DistributionTrips_DistributionTripId",
                table: "CustomerPayments",
                column: "DistributionTripId",
                principalTable: "DistributionTrips",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerPayments_Drivers_DriverId",
                table: "CustomerPayments",
                column: "DriverId",
                principalTable: "Drivers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesDeliveries_DistributionTrips_DistributionTripId",
                table: "SalesDeliveries",
                column: "DistributionTripId",
                principalTable: "DistributionTrips",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesDeliveries_TripStops_TripStopId",
                table: "SalesDeliveries",
                column: "TripStopId",
                principalTable: "TripStops",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesLoadings_DistributionTrips_DistributionTripId",
                table: "SalesLoadings",
                column: "DistributionTripId",
                principalTable: "DistributionTrips",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesLoadings_TripStops_TripStopId",
                table: "SalesLoadings",
                column: "TripStopId",
                principalTable: "TripStops",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesReturns_DistributionTrips_DistributionTripId",
                table: "SalesReturns",
                column: "DistributionTripId",
                principalTable: "DistributionTrips",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesReturns_TripStops_TripStopId",
                table: "SalesReturns",
                column: "TripStopId",
                principalTable: "TripStops",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesReturns_Warehouses_VehicleWarehouseId",
                table: "SalesReturns",
                column: "VehicleWarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CustomerPayments_DistributionTrips_DistributionTripId",
                table: "CustomerPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_CustomerPayments_Drivers_DriverId",
                table: "CustomerPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesDeliveries_DistributionTrips_DistributionTripId",
                table: "SalesDeliveries");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesDeliveries_TripStops_TripStopId",
                table: "SalesDeliveries");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesLoadings_DistributionTrips_DistributionTripId",
                table: "SalesLoadings");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesLoadings_TripStops_TripStopId",
                table: "SalesLoadings");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesReturns_DistributionTrips_DistributionTripId",
                table: "SalesReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesReturns_TripStops_TripStopId",
                table: "SalesReturns");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesReturns_Warehouses_VehicleWarehouseId",
                table: "SalesReturns");

            migrationBuilder.DropTable(
                name: "DriverCollections");

            migrationBuilder.DropTable(
                name: "TripStops");

            migrationBuilder.DropTable(
                name: "DistributionTrips");

            migrationBuilder.DropIndex(
                name: "IX_SalesReturns_DistributionTripId",
                table: "SalesReturns");

            migrationBuilder.DropIndex(
                name: "IX_SalesReturns_TripStopId",
                table: "SalesReturns");

            migrationBuilder.DropIndex(
                name: "IX_SalesReturns_VehicleWarehouseId",
                table: "SalesReturns");

            migrationBuilder.DropIndex(
                name: "IX_SalesLoadings_DistributionTripId",
                table: "SalesLoadings");

            migrationBuilder.DropIndex(
                name: "IX_SalesLoadings_TripStopId",
                table: "SalesLoadings");

            migrationBuilder.DropIndex(
                name: "IX_SalesDeliveries_DistributionTripId",
                table: "SalesDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_SalesDeliveries_TripStopId",
                table: "SalesDeliveries");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_DistributionTripId",
                table: "CustomerPayments");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_DriverId_IsPendingTreasuryHandover",
                table: "CustomerPayments");

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 103, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 104, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 105, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 106, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 107, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 108, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 109, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 110, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 103, 2 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 103, 4 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 105, 4 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 103, 5 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 105, 5 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 103, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 104, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 105, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 106, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 110, 6 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 107, 7 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 108, 7 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 109, 7 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 103, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 110, 8 });

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 103);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 104);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 105);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 106);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 107);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 108);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 109);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 110);

            migrationBuilder.DropColumn(
                name: "DistributionTripId",
                table: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "TripStopId",
                table: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "VehicleWarehouseId",
                table: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "DistributionTripId",
                table: "SalesLoadings");

            migrationBuilder.DropColumn(
                name: "TripStopId",
                table: "SalesLoadings");

            migrationBuilder.DropColumn(
                name: "DistributionTripId",
                table: "SalesDeliveries");

            migrationBuilder.DropColumn(
                name: "TripStopId",
                table: "SalesDeliveries");

            migrationBuilder.DropColumn(
                name: "RequiresRefrigeration",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "VolumeM3PerUnit",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "WeightKgPerUnit",
                table: "Products");

            migrationBuilder.DropColumn(
                name: "DistributionTripId",
                table: "CustomerPayments");

            migrationBuilder.DropColumn(
                name: "DriverId",
                table: "CustomerPayments");

            migrationBuilder.DropColumn(
                name: "IsPendingTreasuryHandover",
                table: "CustomerPayments");

            migrationBuilder.InsertData(
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId" },
                values: new object[,]
                {
                    { 24, 7 },
                    { 32, 7 },
                    { 39, 7 },
                    { 41, 7 }
                });
        }
    }
}
