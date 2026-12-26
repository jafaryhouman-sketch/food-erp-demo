using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class FinancePhaseA : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TreasuryAccountId",
                table: "SupplierPayments",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TreasuryAccountId",
                table: "CustomerPayments",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FinanceCategories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsSystem = table.Column<bool>(type: "boolean", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinanceCategories", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "TreasuryAccounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "Cash"),
                    BankName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AccountNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Iban = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CardNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    AllowNegativeBalance = table.Column<bool>(type: "boolean", nullable: false),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TreasuryAccounts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FinancialDocuments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    DocumentNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false, defaultValue: "Finalized"),
                    TreasuryAccountId = table.Column<int>(type: "integer", nullable: false),
                    CounterTreasuryAccountId = table.Column<int>(type: "integer", nullable: true),
                    FinanceCategoryId = table.Column<int>(type: "integer", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    DocumentDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Reference = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Notes = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    ReversesDocumentId = table.Column<int>(type: "integer", nullable: true),
                    ReversalReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReversedByDocumentId = table.Column<int>(type: "integer", nullable: true),
                    ReversedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialDocuments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FinancialDocuments_FinanceCategories_FinanceCategoryId",
                        column: x => x.FinanceCategoryId,
                        principalTable: "FinanceCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialDocuments_FinancialDocuments_ReversesDocumentId",
                        column: x => x.ReversesDocumentId,
                        principalTable: "FinancialDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialDocuments_TreasuryAccounts_CounterTreasuryAccountId",
                        column: x => x.CounterTreasuryAccountId,
                        principalTable: "TreasuryAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialDocuments_TreasuryAccounts_TreasuryAccountId",
                        column: x => x.TreasuryAccountId,
                        principalTable: "TreasuryAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "FinancialEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TreasuryAccountId = table.Column<int>(type: "integer", nullable: false),
                    EntryType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SourceType = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SourceId = table.Column<int>(type: "integer", nullable: false),
                    SourceDocumentNumber = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    FinancialDocumentId = table.Column<int>(type: "integer", nullable: true),
                    FinanceCategoryId = table.Column<int>(type: "integer", nullable: true),
                    CustomerId = table.Column<int>(type: "integer", nullable: true),
                    SupplierId = table.Column<int>(type: "integer", nullable: true),
                    Amount = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    BalanceAfter = table.Column<decimal>(type: "numeric(18,2)", precision: 18, scale: 2, nullable: false),
                    EntryDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ReversalOfEntryId = table.Column<int>(type: "integer", nullable: true),
                    CreatedByUserId = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinancialEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FinancialEntries_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialEntries_FinanceCategories_FinanceCategoryId",
                        column: x => x.FinanceCategoryId,
                        principalTable: "FinanceCategories",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialEntries_FinancialDocuments_FinancialDocumentId",
                        column: x => x.FinancialDocumentId,
                        principalTable: "FinancialDocuments",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialEntries_Suppliers_SupplierId",
                        column: x => x.SupplierId,
                        principalTable: "Suppliers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinancialEntries_TreasuryAccounts_TreasuryAccountId",
                        column: x => x.TreasuryAccountId,
                        principalTable: "TreasuryAccounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "FinanceCategories",
                columns: new[] { "Id", "CreatedAt", "IdempotencyKey", "IsActive", "IsSystem", "Kind", "Name", "SortOrder" },
                values: new object[,]
                {
                    { 1, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "اجاره", 1 },
                    { 2, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "حقوق و دستمزد", 2 },
                    { 3, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "سوخت و حمل", 3 },
                    { 4, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "تعمیر و نگهداری", 4 },
                    { 5, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "قبوض و خدمات", 5 },
                    { 6, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "کارمزد بانکی", 6 },
                    { 7, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Expense", "سایر هزینه‌ها", 7 },
                    { 8, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Income", "درآمد متفرقه", 1 },
                    { 9, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Income", "فروش ضایعات و اقلام مازاد", 2 },
                    { 10, new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, true, true, "Income", "سایر درآمدها", 3 }
                });

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "Id", "CategoryFa", "Code", "NameFa" },
                values: new object[,]
                {
                    { 82, "خزانه‌داری", "finance.accounts.view", "مشاهده حساب‌های خزانه و مانده‌ها" },
                    { 83, "خزانه‌داری", "finance.accounts.manage", "مدیریت حساب‌های خزانه و دسته‌بندی مالی" },
                    { 84, "خزانه‌داری", "finance.entries.view", "مشاهده دفتر اسناد مالی" },
                    { 85, "خزانه‌داری", "finance.documents.view", "مشاهده سندهای مالی" },
                    { 86, "خزانه‌داری", "finance.documents.create", "ثبت سند مالی (هزینه/درآمد/انتقال/افتتاحیه)" },
                    { 87, "خزانه‌داری", "finance.documents.reverse", "برگشت سند مالی" }
                });

            migrationBuilder.InsertData(
                table: "Roles",
                columns: new[] { "Id", "Code", "DescriptionFa", "IsSystem", "NameFa" },
                values: new object[,]
                {
                    { 12, "finance-operator", "مشاهده خزانه و دفتر و ثبت سند مالی، بدون مدیریت حساب و برگشت سند", true, "کارشناس مالی" },
                    { 13, "finance-viewer", "فقط مشاهده حساب‌های خزانه، دفتر و سندهای مالی", true, "مشاهده‌گر مالی" }
                });

            migrationBuilder.InsertData(
                table: "TreasuryAccounts",
                columns: new[] { "Id", "AccountNumber", "AllowNegativeBalance", "BankName", "CardNumber", "Code", "CreatedAt", "CreatedByUserId", "Iban", "IdempotencyKey", "IsActive", "IsDefault", "Name", "Notes", "Type", "UpdatedAt" },
                values: new object[] { 1, null, true, null, null, "CASH-MAIN", new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc), null, null, null, true, true, "صندوق اصلی", "حساب پیش‌فرض ساخته‌شده با فاز A خزانه‌داری؛ پس از ثبت سند افتتاحیه‌ی واقعی، اجازه‌ی مانده‌ی منفی آن را خاموش کنید.", "Cash", new DateTime(2026, 12, 26, 0, 0, 0, 0, DateTimeKind.Utc) });

            migrationBuilder.InsertData(
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId" },
                values: new object[,]
                {
                    { 82, 1 },
                    { 83, 1 },
                    { 84, 1 },
                    { 85, 1 },
                    { 86, 1 },
                    { 87, 1 },
                    { 82, 8 },
                    { 83, 8 },
                    { 84, 8 },
                    { 85, 8 },
                    { 86, 8 },
                    { 87, 8 },
                    { 24, 12 },
                    { 29, 12 },
                    { 44, 12 },
                    { 47, 12 },
                    { 48, 12 },
                    { 56, 12 },
                    { 71, 12 },
                    { 75, 12 },
                    { 79, 12 },
                    { 80, 12 },
                    { 82, 12 },
                    { 84, 12 },
                    { 85, 12 },
                    { 86, 12 },
                    { 44, 13 },
                    { 47, 13 },
                    { 79, 13 },
                    { 82, 13 },
                    { 84, 13 },
                    { 85, 13 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_SupplierPayments_TreasuryAccountId",
                table: "SupplierPayments",
                column: "TreasuryAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_TreasuryAccountId",
                table: "CustomerPayments",
                column: "TreasuryAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FinanceCategories_IdempotencyKey",
                table: "FinanceCategories",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FinanceCategories_Kind_Name",
                table: "FinanceCategories",
                columns: new[] { "Kind", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_CounterTreasuryAccountId",
                table: "FinancialDocuments",
                column: "CounterTreasuryAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_DocumentNumber",
                table: "FinancialDocuments",
                column: "DocumentNumber",
                unique: true,
                filter: "\"DocumentNumber\" <> ''");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_FinanceCategoryId",
                table: "FinancialDocuments",
                column: "FinanceCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_IdempotencyKey",
                table: "FinancialDocuments",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_ReversesDocumentId",
                table: "FinancialDocuments",
                column: "ReversesDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_TreasuryAccountId_DocumentDate",
                table: "FinancialDocuments",
                columns: new[] { "TreasuryAccountId", "DocumentDate" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialDocuments_Type_Status",
                table: "FinancialDocuments",
                columns: new[] { "Type", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_CustomerId",
                table: "FinancialEntries",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_EntryDate_EntryType",
                table: "FinancialEntries",
                columns: new[] { "EntryDate", "EntryType" });

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_FinanceCategoryId",
                table: "FinancialEntries",
                column: "FinanceCategoryId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_FinancialDocumentId",
                table: "FinancialEntries",
                column: "FinancialDocumentId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_SourceType_SourceId_EntryType_TreasuryAcco~",
                table: "FinancialEntries",
                columns: new[] { "SourceType", "SourceId", "EntryType", "TreasuryAccountId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_SupplierId",
                table: "FinancialEntries",
                column: "SupplierId");

            migrationBuilder.CreateIndex(
                name: "IX_FinancialEntries_TreasuryAccountId_Id",
                table: "FinancialEntries",
                columns: new[] { "TreasuryAccountId", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryAccounts_Code",
                table: "TreasuryAccounts",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryAccounts_IdempotencyKey",
                table: "TreasuryAccounts",
                column: "IdempotencyKey",
                unique: true,
                filter: "\"IdempotencyKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryAccounts_IsDefault",
                table: "TreasuryAccounts",
                column: "IsDefault",
                unique: true,
                filter: "\"IsDefault\"");

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerPayments_TreasuryAccounts_TreasuryAccountId",
                table: "CustomerPayments",
                column: "TreasuryAccountId",
                principalTable: "TreasuryAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SupplierPayments_TreasuryAccounts_TreasuryAccountId",
                table: "SupplierPayments",
                column: "TreasuryAccountId",
                principalTable: "TreasuryAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CustomerPayments_TreasuryAccounts_TreasuryAccountId",
                table: "CustomerPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_SupplierPayments_TreasuryAccounts_TreasuryAccountId",
                table: "SupplierPayments");

            migrationBuilder.DropTable(
                name: "FinancialEntries");

            migrationBuilder.DropTable(
                name: "FinancialDocuments");

            migrationBuilder.DropTable(
                name: "FinanceCategories");

            migrationBuilder.DropTable(
                name: "TreasuryAccounts");

            migrationBuilder.DropIndex(
                name: "IX_SupplierPayments_TreasuryAccountId",
                table: "SupplierPayments");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_TreasuryAccountId",
                table: "CustomerPayments");

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 82, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 83, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 84, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 85, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 86, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 87, 1 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 82, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 83, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 84, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 85, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 86, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 87, 8 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 24, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 29, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 44, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 47, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 48, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 56, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 71, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 75, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 79, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 80, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 82, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 84, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 85, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 86, 12 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 44, 13 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 47, 13 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 79, 13 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 82, 13 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 84, 13 });

            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { 85, 13 });

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 82);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 83);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 84);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 85);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 86);

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: 87);

            migrationBuilder.DeleteData(
                table: "Roles",
                keyColumn: "Id",
                keyValue: 12);

            migrationBuilder.DeleteData(
                table: "Roles",
                keyColumn: "Id",
                keyValue: 13);

            migrationBuilder.DropColumn(
                name: "TreasuryAccountId",
                table: "SupplierPayments");

            migrationBuilder.DropColumn(
                name: "TreasuryAccountId",
                table: "CustomerPayments");
        }
    }
}
