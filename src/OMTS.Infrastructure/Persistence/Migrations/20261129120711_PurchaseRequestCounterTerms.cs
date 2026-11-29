using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseRequestCounterTerms : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests");

            migrationBuilder.AddColumn<string>(
                name: "CounterNote",
                table: "PurchaseRequests",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CounteredAt",
                table: "PurchaseRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "ProposedPickupDate",
                table: "PurchaseRequests",
                type: "date",
                nullable: true);

            // A proposal made before the pickup date was proposed with it kept the date of the request (owner decisions of 29/11/2026).
            migrationBuilder.Sql("UPDATE [PurchaseRequests] SET [ProposedPickupDate] = [PickupDate] WHERE [ProposedAt] IS NOT NULL;");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests",
                sql: "([ProposedAt] IS NULL AND [ProposedCages] IS NULL AND [ProposedPricePerKg] IS NULL AND [ProposedPickupDate] IS NULL AND [ProposedByAccountId] IS NULL AND [ProposalAgreedAt] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ProposedCages] IS NOT NULL AND [ProposedCages] > 0 AND [ProposedCages] <= [RequestedCages] AND [ProposedPricePerKg] IS NOT NULL AND [ProposedPickupDate] IS NOT NULL AND [ProposedByAccountId] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "CounterNote",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "CounteredAt",
                table: "PurchaseRequests");

            migrationBuilder.DropColumn(
                name: "ProposedPickupDate",
                table: "PurchaseRequests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests",
                sql: "([ProposedAt] IS NULL AND [ProposedCages] IS NULL AND [ProposedPricePerKg] IS NULL AND [ProposedByAccountId] IS NULL AND [ProposalAgreedAt] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ProposedCages] IS NOT NULL AND [ProposedCages] > 0 AND [ProposedCages] <= [RequestedCages] AND [ProposedPricePerKg] IS NOT NULL AND [ProposedByAccountId] IS NOT NULL)");
        }
    }
}
