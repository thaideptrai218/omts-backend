using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HarvestPlanResponsibleAndClosedLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ResponsibleAccountId",
                table: "HarvestPlans",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ClosedAt",
                table: "HarvestPlanLines",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ClosedByAccountId",
                table: "HarvestPlanLines",
                type: "uniqueidentifier",
                nullable: true);

            // A plan made before the choice is in the charge of the one person in charge of its rafts; with several, of who made it (null).
            migrationBuilder.Sql("""
                UPDATE p SET p.ResponsibleAccountId = r.AccountId
                FROM HarvestPlans p
                JOIN (
                    SELECT l.PlanId, CAST(MIN(CAST(w.ResponsibleAccountId AS char(36))) AS uniqueidentifier) AS AccountId
                    FROM HarvestPlanLines l JOIN WorkDayPlans w ON w.HarvestPlanLineId = l.Id
                    GROUP BY l.PlanId
                    HAVING COUNT(DISTINCT w.ResponsibleAccountId) = 1
                ) r ON r.PlanId = p.Id;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlans_ResponsibleAccountId",
                table: "HarvestPlans",
                column: "ResponsibleAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanLines_ClosedByAccountId",
                table: "HarvestPlanLines",
                column: "ClosedByAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestPlanLines_Accounts_ClosedByAccountId",
                table: "HarvestPlanLines",
                column: "ClosedByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestPlans_Accounts_ResponsibleAccountId",
                table: "HarvestPlans",
                column: "ResponsibleAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HarvestPlanLines_Accounts_ClosedByAccountId",
                table: "HarvestPlanLines");

            migrationBuilder.DropForeignKey(
                name: "FK_HarvestPlans_Accounts_ResponsibleAccountId",
                table: "HarvestPlans");

            migrationBuilder.DropIndex(
                name: "IX_HarvestPlans_ResponsibleAccountId",
                table: "HarvestPlans");

            migrationBuilder.DropIndex(
                name: "IX_HarvestPlanLines_ClosedByAccountId",
                table: "HarvestPlanLines");

            migrationBuilder.DropColumn(
                name: "ResponsibleAccountId",
                table: "HarvestPlans");

            migrationBuilder.DropColumn(
                name: "ClosedAt",
                table: "HarvestPlanLines");

            migrationBuilder.DropColumn(
                name: "ClosedByAccountId",
                table: "HarvestPlanLines");
        }
    }
}
