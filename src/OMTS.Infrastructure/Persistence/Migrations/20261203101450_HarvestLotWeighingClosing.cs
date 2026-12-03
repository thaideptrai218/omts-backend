using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HarvestLotWeighingClosing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "WeighingCloseReason",
                table: "HarvestLots",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WeighingClosedAt",
                table: "HarvestLots",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WeighingClosedByAccountId",
                table: "HarvestLots",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLots_WeighingClosedByAccountId",
                table: "HarvestLots",
                column: "WeighingClosedByAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestLots_Accounts_WeighingClosedByAccountId",
                table: "HarvestLots",
                column: "WeighingClosedByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Weighings agreed before there was a closing (decision of 03/12/2026) stay invoiceable: closed as of the agreement. EXEC, so the idempotent script parses before the columns exist.
            migrationBuilder.Sql("EXEC(N'UPDATE [HarvestLots] SET [WeighingClosedAt] = [WeighingAgreedAt] WHERE [WeighingAgreedAt] IS NOT NULL AND [WeighingAgreedKg] = [WeighedKg] AND [WeighingAgreedFor] = [WeighedAt]')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HarvestLots_Accounts_WeighingClosedByAccountId",
                table: "HarvestLots");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLots_WeighingClosedByAccountId",
                table: "HarvestLots");

            migrationBuilder.DropColumn(
                name: "WeighingCloseReason",
                table: "HarvestLots");

            migrationBuilder.DropColumn(
                name: "WeighingClosedAt",
                table: "HarvestLots");

            migrationBuilder.DropColumn(
                name: "WeighingClosedByAccountId",
                table: "HarvestLots");
        }
    }
}
