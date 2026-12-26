using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Haseb.Api.Migrations
{
    /// <inheritdoc />
    public partial class TransferQuarantinePhase4 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "CancelledAt",
                table: "StockTransfers",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "StockTransfers",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TransitWarehouseId",
                table: "StockTransfers",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ShortageQuantity",
                table: "StockTransferLines",
                type: "numeric(18,3)",
                precision: 18,
                scale: 3,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<bool>(
                name: "IsReturnBatch",
                table: "StockBatches",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "TransferOperations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StockTransferId = table.Column<int>(type: "integer", nullable: false),
                    OperationType = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransferOperations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TransferOperations_StockTransfers_StockTransferId",
                        column: x => x.StockTransferId,
                        principalTable: "StockTransfers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StockTransfers_TransitWarehouseId",
                table: "StockTransfers",
                column: "TransitWarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_TransferOperations_IdempotencyKey",
                table: "TransferOperations",
                column: "IdempotencyKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TransferOperations_StockTransferId",
                table: "TransferOperations",
                column: "StockTransferId");

            migrationBuilder.AddForeignKey(
                name: "FK_StockTransfers_Warehouses_TransitWarehouseId",
                table: "StockTransfers",
                column: "TransitWarehouseId",
                principalTable: "Warehouses",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_StockTransfers_Warehouses_TransitWarehouseId",
                table: "StockTransfers");

            migrationBuilder.DropTable(
                name: "TransferOperations");

            migrationBuilder.DropIndex(
                name: "IX_StockTransfers_TransitWarehouseId",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "CancelledAt",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "Reason",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "TransitWarehouseId",
                table: "StockTransfers");

            migrationBuilder.DropColumn(
                name: "ShortageQuantity",
                table: "StockTransferLines");

            migrationBuilder.DropColumn(
                name: "IsReturnBatch",
                table: "StockBatches");
        }
    }
}
