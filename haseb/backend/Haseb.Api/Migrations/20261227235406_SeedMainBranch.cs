using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class SeedMainBranch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // idempotent: روی دیتابیس موجود شرکت/شعبه‌ی اصلی از قبل هست.
            migrationBuilder.Sql(
                "INSERT INTO \"Companies\" (\"Id\", \"IsActive\", \"Name\") " +
                "VALUES (1, true, 'شرکت پیش‌فرض') ON CONFLICT (\"Id\") DO NOTHING");
            migrationBuilder.Sql(
                "INSERT INTO \"Branches\" (\"Id\", \"CompanyId\", \"IsActive\", \"Name\") " +
                "VALUES (1, 1, true, 'شعبه اصلی') ON CONFLICT (\"Id\") DO NOTHING");
            migrationBuilder.Sql(
                "SELECT setval(pg_get_serial_sequence('\"Companies\"', 'Id'), " +
                "GREATEST((SELECT COALESCE(MAX(\"Id\"), 1) FROM \"Companies\"), 1))");
            migrationBuilder.Sql(
                "SELECT setval(pg_get_serial_sequence('\"Branches\"', 'Id'), " +
                "GREATEST((SELECT COALESCE(MAX(\"Id\"), 1) FROM \"Branches\"), 1))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // شرکت/شعبه‌ی اصلی داده‌ی واقعی است؛ در بازگشت حذف نمی‌شود.
        }
    }
}
