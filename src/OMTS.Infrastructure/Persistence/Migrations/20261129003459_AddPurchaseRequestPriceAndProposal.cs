using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPurchaseRequestPriceAndProposal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "PricePerCage",
                table: "PurchaseRequests",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposalAgreedAt",
                table: "PurchaseRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProposalNote",
                table: "PurchaseRequests",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposedAt",
                table: "PurchaseRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProposedByAccountId",
                table: "PurchaseRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposedCages",
                table: "PurchaseRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ProposedPricePerCage",
                table: "PurchaseRequests",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: true);

            migrationBuilder.InsertData(
                table: "Statuses",
                columns: new[] { "Id", "Code", "DisplayName", "Group", "IsFinal", "SortOrder" },
                values: new object[] { 3207, "AWAITING_TRADER_AGREEMENT", "Awaiting trader agreement", "PURCHASE_REQUEST", false, 7 });

            migrationBuilder.CreateIndex(
                name: "IX_PurchaseRequests_ProposedByAccountId",
                table: "PurchaseRequests",
                column: "ProposedByAccountId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Prices",
                table: "PurchaseRequests",
                sql: "([PricePerCage] IS NULL OR [PricePerCage] > 0) AND ([ProposedPricePerCage] IS NULL OR [ProposedPricePerCage] > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests",
                sql: "([ProposedAt] IS NULL AND [ProposedCages] IS NULL AND [ProposedPricePerCage] IS NULL AND [ProposedByAccountId] IS NULL AND [ProposalAgreedAt] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ProposedCages] IS NOT NULL AND [ProposedCages] > 0 AND [ProposedCages] <= [RequestedCages] AND [ProposedPricePerCage] IS NOT NULL AND [ProposedByAccountId] IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_PurchaseRequests_Accounts_ProposedByAccountId",
                table: "PurchaseRequests",
                column: "ProposedByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PurchaseRequests_Accounts_ProposedByAccountId",
                table: "PurchaseRequests");

            migrationBuilder.DropIndex(
                name: "IX_PurchaseRequests_ProposedByAccountId",
                table: "PurchaseRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Prices",
                table: "PurchaseRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests");

            migrationBuilder.DeleteData(
                table: "Statuses",
                keyColumn: "Id",
                keyValue: 3207);

            migrationBuilder.DropColumn(
                name: "PricePerCage",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposalAgreedAt",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposalNote",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposedAt",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposedByAccountId",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposedCages",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposedPricePerCage",
                table: "PurchaseRequests");
        }
    }
}
