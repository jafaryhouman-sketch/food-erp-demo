using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class BranchIsolationTreasury : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_TreasuryAccounts_IsDefault",
                table: "TreasuryAccounts");

            migrationBuilder.AddColumn<int>(
                name: "BranchId",
                table: "TreasuryAccounts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.UpdateData(
                table: "TreasuryAccounts",
                keyColumn: "Id",
                keyValue: 1,
                column: "BranchId",
                value: 1);

            // حساب‌های موجود به شعبه‌ی اصلی (کمترین شناسه) منتسب می‌شوند.
            migrationBuilder.Sql(
                "UPDATE \"TreasuryAccounts\" SET \"BranchId\" = " +
                "(SELECT MIN(\"Id\") FROM \"Branches\") " +
                "WHERE \"BranchId\" = 0 AND EXISTS (SELECT 1 FROM \"Branches\")");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryAccounts_BranchId",
                table: "TreasuryAccounts",
                column: "BranchId");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryAccounts_BranchId_IsDefault",
                table: "TreasuryAccounts",
                columns: new[] { "BranchId", "IsDefault" },
                unique: true,
                filter: "\"IsDefault\"");

            migrationBuilder.AddForeignKey(
                name: "FK_TreasuryAccounts_Branches_BranchId",
                table: "TreasuryAccounts",
                column: "BranchId",
                principalTable: "Branches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TreasuryAccounts_Branches_BranchId",
                table: "TreasuryAccounts");

            migrationBuilder.DropIndex(
                name: "IX_TreasuryAccounts_BranchId",
                table: "TreasuryAccounts");

            migrationBuilder.DropIndex(
                name: "IX_TreasuryAccounts_BranchId_IsDefault",
                table: "TreasuryAccounts");

            migrationBuilder.DropColumn(
                name: "BranchId",
                table: "TreasuryAccounts");

            migrationBuilder.CreateIndex(
                name: "IX_TreasuryAccounts_IsDefault",
                table: "TreasuryAccounts",
                column: "IsDefault",
                unique: true,
                filter: "\"IsDefault\"");
        }
    }
}
