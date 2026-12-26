using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class AuthPhaseA : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Permissions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    NameFa = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    CategoryFa = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Permissions", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Roles",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    NameFa = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DescriptionFa = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    IsSystem = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Roles", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Users",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Username = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    UsernameNormalized = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PasswordHash = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    MustChangePassword = table.Column<bool>(type: "boolean", nullable: false),
                    FailedLoginCount = table.Column<int>(type: "integer", nullable: false),
                    LockoutEndUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastLoginAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    PasswordChangedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Users", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RolePermissions",
                columns: table => new
                {
                    RoleId = table.Column<int>(type: "integer", nullable: false),
                    PermissionId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RolePermissions", x => new { x.RoleId, x.PermissionId });
                    table.ForeignKey(
                        name: "FK_RolePermissions_Permissions_PermissionId",
                        column: x => x.PermissionId,
                        principalTable: "Permissions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RolePermissions_Roles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "RefreshTokens",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    FamilyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RevokedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RevocationReason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    ReplacedByTokenId = table.Column<long>(type: "bigint", nullable: true),
                    CreatedByIp = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    UserAgent = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RefreshTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RefreshTokens_RefreshTokens_ReplacedByTokenId",
                        column: x => x.ReplacedByTokenId,
                        principalTable: "RefreshTokens",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RefreshTokens_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserRoles",
                columns: table => new
                {
                    UserId = table.Column<int>(type: "integer", nullable: false),
                    RoleId = table.Column<int>(type: "integer", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    AssignedByUserId = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserRoles", x => new { x.UserId, x.RoleId });
                    table.ForeignKey(
                        name: "FK_UserRoles_Roles_RoleId",
                        column: x => x.RoleId,
                        principalTable: "Roles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserRoles_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "Id", "CategoryFa", "Code", "NameFa" },
                values: new object[,]
                {
                    { 1, "کالاها", "products.view", "مشاهده کالاها" },
                    { 2, "کالاها", "products.create", "ایجاد کالا" },
                    { 3, "کالاها", "products.update", "ویرایش کالا" },
                    { 4, "کالاها", "products.delete", "حذف کالا" },
                    { 5, "انبار", "inventory.view", "مشاهده موجودی و گردش انبار" },
                    { 6, "انبار", "inventory.adjust", "ثبت گردش دستی انبار" },
                    { 7, "انبار", "inventory.receive", "ثبت رسید ورود کالا" },
                    { 8, "انبار", "inventory.minimum.update", "تنظیم حداقل موجودی" },
                    { 9, "انبار", "inventory.alerts.view", "مشاهده هشدارهای انبار" },
                    { 10, "رزرو موجودی", "reservations.view", "مشاهده رزروها" },
                    { 11, "رزرو موجودی", "reservations.create", "ایجاد رزرو" },
                    { 12, "رزرو موجودی", "reservations.release", "آزادسازی رزرو" },
                    { 13, "رزرو موجودی", "reservations.consume", "مصرف رزرو" },
                    { 14, "انبارها", "warehouses.view", "مشاهده انبارها" },
                    { 15, "انبارها", "warehouses.manage", "مدیریت انبارها" },
                    { 16, "انتقال بین انبارها", "transfers.view", "مشاهده انتقال‌ها" },
                    { 17, "انتقال بین انبارها", "transfers.create", "ایجاد انتقال" },
                    { 18, "انتقال بین انبارها", "transfers.ship", "ارسال انتقال" },
                    { 19, "انتقال بین انبارها", "transfers.receive", "دریافت انتقال" },
                    { 20, "انتقال بین انبارها", "transfers.cancel", "لغو انتقال" },
                    { 21, "قرنطینه و ضایعات", "quarantine.return", "ثبت برگشت به قرنطینه" },
                    { 22, "قرنطینه و ضایعات", "quarantine.release", "آزادسازی از قرنطینه" },
                    { 23, "قرنطینه و ضایعات", "inventory.writeoff", "ثبت ضایعات و کسری" },
                    { 24, "مشتریان", "customers.view", "مشاهده مشتریان" },
                    { 25, "مشتریان", "customers.create", "ایجاد مشتری" },
                    { 26, "مشتریان", "customers.update", "ویرایش مشتری" },
                    { 27, "مشتریان", "customers.activate", "فعال/غیرفعال‌سازی مشتری" },
                    { 28, "مشتریان", "customers.delete", "حذف مشتری" },
                    { 29, "مشتریان", "customers.balance.view", "مانده و صورت‌حساب مشتری" },
                    { 30, "لیست‌های قیمت", "price-lists.view", "مشاهده لیست‌های قیمت" },
                    { 31, "لیست‌های قیمت", "price-lists.manage", "مدیریت لیست‌های قیمت" },
                    { 32, "سفارش‌ها", "orders.view", "مشاهده سفارش‌ها" },
                    { 33, "سفارش‌ها", "orders.create", "ایجاد سفارش" },
                    { 34, "سفارش‌ها", "orders.update", "ویرایش سفارش" },
                    { 35, "سفارش‌ها", "orders.confirm", "تأیید سفارش" },
                    { 36, "سفارش‌ها", "orders.cancel", "لغو سفارش" },
                    { 37, "سفارش‌ها", "orders.re-reserve", "رزرو مجدد سفارش" },
                    { 38, "سفارش‌ها", "orders.load", "بارگیری سفارش" },
                    { 39, "سفارش‌ها", "orders.deliver", "تحویل سفارش" },
                    { 40, "سفارش‌ها", "orders.complete", "تکمیل سفارش" },
                    { 41, "سفارش‌ها", "orders.returns.create", "ثبت برگشت سفارش" },
                    { 42, "تأییدها", "orders.credit.approve", "تأیید عبور از سقف اعتبار" },
                    { 43, "تأییدها", "orders.discount.approve", "تأیید تخفیف بالاتر از سقف" },
                    { 44, "فاکتورها", "invoices.view", "مشاهده فاکتورها" },
                    { 45, "برگشت‌ها", "returns.view", "مشاهده برگشت‌ها" },
                    { 46, "برگشت‌ها", "returns.approve", "تأیید و بازرسی برگشت" },
                    { 47, "پرداخت‌ها", "payments.view", "مشاهده پرداخت‌ها" },
                    { 48, "پرداخت‌ها", "payments.create", "ثبت پرداخت" },
                    { 49, "پرداخت‌ها", "payments.reverse", "برگشت پرداخت" },
                    { 50, "پرداخت‌ها", "customers.credit.apply", "اعمال اعتبار مشتری روی فاکتور" },
                    { 51, "گزارش‌ها", "reports.overdue.view", "گزارش فاکتورهای سررسیدگذشته" },
                    { 52, "مدیریت سیستم", "users.manage", "مدیریت کاربران" },
                    { 53, "مدیریت سیستم", "roles.manage", "مدیریت نقش‌ها و دسترسی‌ها" },
                    { 54, "مدیریت سیستم", "audit.view", "مشاهده گزارش ممیزی" },
                    { 55, "مدیریت سیستم", "settings.manage", "مدیریت تنظیمات سیستم" }
                });

            migrationBuilder.InsertData(
                table: "Roles",
                columns: new[] { "Id", "Code", "DescriptionFa", "IsSystem", "NameFa" },
                values: new object[,]
                {
                    { 1, "system-admin", "همه‌ی دسترسی‌ها؛ مدیریت کاربران و نقش‌ها", true, "مدیر سیستم" },
                    { 2, "sales-manager", "مشتری، قیمت، سفارش و تأیید اعتبار/تخفیف", true, "مدیر فروش" },
                    { 3, "sales-rep", "ثبت مشتری و سفارش، بدون تأیید استثنا", true, "کارشناس فروش / ویزیتور" },
                    { 4, "warehouse-manager", "همه‌ی عملیات انبار، ضایعات و بازرسی برگشت", true, "مدیر انبار" },
                    { 5, "storekeeper", "رسید، گردش، رزرو، انتقال و بارگیری", true, "انباردار" },
                    { 6, "distribution-manager", "بارگیری، تحویل، تکمیل و برگشت سفارش", true, "مدیر توزیع" },
                    { 7, "driver", "مشاهده و تحویل سفارش، ثبت برگشت", true, "راننده" },
                    { 8, "finance-manager", "فاکتور، پرداخت، اعمال اعتبار و گزارش سررسید", true, "مدیر مالی" },
                    { 9, "operator", "مشاهده و ثبت پایه‌ی سفارش", true, "اپراتور" }
                });

            migrationBuilder.InsertData(
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId" },
                values: new object[,]
                {
                    { 1, 1 },
                    { 2, 1 },
                    { 3, 1 },
                    { 4, 1 },
                    { 5, 1 },
                    { 6, 1 },
                    { 7, 1 },
                    { 8, 1 },
                    { 9, 1 },
                    { 10, 1 },
                    { 11, 1 },
                    { 12, 1 },
                    { 13, 1 },
                    { 14, 1 },
                    { 15, 1 },
                    { 16, 1 },
                    { 17, 1 },
                    { 18, 1 },
                    { 19, 1 },
                    { 20, 1 },
                    { 21, 1 },
                    { 22, 1 },
                    { 23, 1 },
                    { 24, 1 },
                    { 25, 1 },
                    { 26, 1 },
                    { 27, 1 },
                    { 28, 1 },
                    { 29, 1 },
                    { 30, 1 },
                    { 31, 1 },
                    { 32, 1 },
                    { 33, 1 },
                    { 34, 1 },
                    { 35, 1 },
                    { 36, 1 },
                    { 37, 1 },
                    { 38, 1 },
                    { 39, 1 },
                    { 40, 1 },
                    { 41, 1 },
                    { 42, 1 },
                    { 43, 1 },
                    { 44, 1 },
                    { 45, 1 },
                    { 46, 1 },
                    { 47, 1 },
                    { 48, 1 },
                    { 49, 1 },
                    { 50, 1 },
                    { 51, 1 },
                    { 52, 1 },
                    { 53, 1 },
                    { 54, 1 },
                    { 55, 1 },
                    { 1, 2 },
                    { 5, 2 },
                    { 9, 2 },
                    { 24, 2 },
                    { 25, 2 },
                    { 26, 2 },
                    { 27, 2 },
                    { 29, 2 },
                    { 30, 2 },
                    { 31, 2 },
                    { 32, 2 },
                    { 33, 2 },
                    { 34, 2 },
                    { 35, 2 },
                    { 36, 2 },
                    { 37, 2 },
                    { 40, 2 },
                    { 41, 2 },
                    { 42, 2 },
                    { 43, 2 },
                    { 44, 2 },
                    { 45, 2 },
                    { 47, 2 },
                    { 51, 2 },
                    { 1, 3 },
                    { 5, 3 },
                    { 24, 3 },
                    { 25, 3 },
                    { 26, 3 },
                    { 29, 3 },
                    { 30, 3 },
                    { 32, 3 },
                    { 33, 3 },
                    { 34, 3 },
                    { 35, 3 },
                    { 36, 3 },
                    { 37, 3 },
                    { 44, 3 },
                    { 1, 4 },
                    { 2, 4 },
                    { 3, 4 },
                    { 5, 4 },
                    { 6, 4 },
                    { 7, 4 },
                    { 8, 4 },
                    { 9, 4 },
                    { 10, 4 },
                    { 11, 4 },
                    { 12, 4 },
                    { 13, 4 },
                    { 14, 4 },
                    { 15, 4 },
                    { 16, 4 },
                    { 17, 4 },
                    { 18, 4 },
                    { 19, 4 },
                    { 20, 4 },
                    { 21, 4 },
                    { 22, 4 },
                    { 23, 4 },
                    { 32, 4 },
                    { 45, 4 },
                    { 46, 4 },
                    { 1, 5 },
                    { 5, 5 },
                    { 6, 5 },
                    { 7, 5 },
                    { 9, 5 },
                    { 10, 5 },
                    { 12, 5 },
                    { 13, 5 },
                    { 14, 5 },
                    { 16, 5 },
                    { 18, 5 },
                    { 19, 5 },
                    { 21, 5 },
                    { 32, 5 },
                    { 38, 5 },
                    { 1, 6 },
                    { 5, 6 },
                    { 14, 6 },
                    { 16, 6 },
                    { 18, 6 },
                    { 19, 6 },
                    { 24, 6 },
                    { 32, 6 },
                    { 38, 6 },
                    { 39, 6 },
                    { 40, 6 },
                    { 41, 6 },
                    { 44, 6 },
                    { 45, 6 },
                    { 24, 7 },
                    { 32, 7 },
                    { 39, 7 },
                    { 41, 7 },
                    { 1, 8 },
                    { 24, 8 },
                    { 29, 8 },
                    { 30, 8 },
                    { 32, 8 },
                    { 44, 8 },
                    { 45, 8 },
                    { 47, 8 },
                    { 48, 8 },
                    { 49, 8 },
                    { 50, 8 },
                    { 51, 8 },
                    { 1, 9 },
                    { 5, 9 },
                    { 24, 9 },
                    { 32, 9 },
                    { 33, 9 },
                    { 44, 9 }
                });

            migrationBuilder.CreateIndex(
                name: "IX_Permissions_Code",
                table: "Permissions",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_FamilyId",
                table: "RefreshTokens",
                column: "FamilyId");

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_ReplacedByTokenId",
                table: "RefreshTokens",
                column: "ReplacedByTokenId");

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_TokenHash",
                table: "RefreshTokens",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RefreshTokens_UserId",
                table: "RefreshTokens",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_RolePermissions_PermissionId",
                table: "RolePermissions",
                column: "PermissionId");

            migrationBuilder.CreateIndex(
                name: "IX_Roles_Code",
                table: "Roles",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserRoles_RoleId",
                table: "UserRoles",
                column: "RoleId");

            migrationBuilder.CreateIndex(
                name: "IX_Users_UsernameNormalized",
                table: "Users",
                column: "UsernameNormalized",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RefreshTokens");

            migrationBuilder.DropTable(
                name: "RolePermissions");

            migrationBuilder.DropTable(
                name: "UserRoles");

            migrationBuilder.DropTable(
                name: "Permissions");

            migrationBuilder.DropTable(
                name: "Roles");

            migrationBuilder.DropTable(
                name: "Users");
        }
    }
}
