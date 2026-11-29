using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPurchaseRequestPlacedBy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "PlacedByAccountId",
                table: "PurchaseRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseRequests_PlacedByAccountId",
                table: "PurchaseRequests",
                column: "PlacedByAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseRequests_Accounts_PlacedByAccountId",
                table: "PurchaseRequests",
                column: "PlacedByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseRequests_Accounts_PlacedByAccountId",
                table: "PurchaseRequests");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseRequests_PlacedByAccountId",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "PlacedByAccountId",
                table: "PurchaseRequests");
        }
    }
}
