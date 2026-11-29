using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FarmingFlowByKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_SourceBatch",
                table: "WorkDayPlans");

            migrationBuilder.AddColumn<string>(
                name: "NurseryAction",
                table: "WorkDayPlans",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceSeedLotLineId",
                table: "WorkDayPlans",
                type: "uniqueidentifier",
                nullable: true);

            // Nursery plans made before the action existed: a plan with no batch starts one, a plan with a batch cares for it.
            migrationBuilder.Sql("UPDATE [WorkDayPlans] SET [NurseryAction] = CASE WHEN [NurseryBatchId] IS NULL THEN 'Start' ELSE 'Care' END WHERE [Kind] = 'Nursery'");

            // A cycle is "raft X farms kind Y": a cycle drawn from a nursery batch takes the kind (product) of that batch's seed item where it has none. The batch stays on the cycle as history.
            migrationBuilder.Sql(@"UPDATE c SET c.[ProductId] = i.[ProductId]
FROM [CultivationCycles] c
JOIN [NurseryBatches] b ON b.[Id] = c.[NurseryBatchId]
JOIN [PurchaseReceiptLines] l ON l.[Id] = b.[SeedLotLineId]
JOIN [FarmingInputItems] i ON i.[Id] = l.[ItemId]
WHERE c.[ProductId] IS NULL AND i.[ProductId] IS NOT NULL");

            // Harvest plans (KHT) no longer have the steps Nhận (Received 4206) and Bàn giao (HandedOver 4207), nor a manual Hoàn thành: Received becomes Đã chốt (Assigned 4202); a HandedOver or Harvesting plan whose every
            // line is done (a lot recorded, or every lane left out) becomes Completed (4204); a HandedOver plan with a line still open goes back to Harvesting (4203).
            migrationBuilder.Sql("UPDATE [HarvestPlans] SET [StatusId] = 4202 WHERE [StatusId] = 4206");
            migrationBuilder.Sql(@"UPDATE p SET p.[StatusId] = 4204, p.[CompletedAt] = COALESCE(p.[CompletedAt], SYSDATETIMEOFFSET())
FROM [HarvestPlans] p
WHERE p.[StatusId] IN (4203, 4207)
  AND EXISTS (SELECT 1 FROM [HarvestPlanLines] l0 WHERE l0.[PlanId] = p.[Id])
  AND NOT EXISTS (
    SELECT 1 FROM [HarvestPlanLines] l
    WHERE l.[PlanId] = p.[Id]
      AND NOT EXISTS (SELECT 1 FROM [HarvestLots] lot WHERE lot.[HarvestPlanLineId] = l.[Id])
      AND NOT (EXISTS (SELECT 1 FROM [HarvestPlanLanes] x WHERE x.[LineId] = l.[Id])
               AND NOT EXISTS (SELECT 1 FROM [HarvestPlanLanes] x WHERE x.[LineId] = l.[Id] AND x.[SkippedAt] IS NULL)))");
            migrationBuilder.Sql("UPDATE [HarvestPlans] SET [StatusId] = 4203 WHERE [StatusId] = 4207");

            migrationBuilder.CreateIndex(
                name: "IX_WorkDayPlans_SourceSeedLotLineId",
                table: "WorkDayPlans",
                column: "SourceSeedLotLineId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_ExpectedQuantity",
                table: "WorkDayPlans",
                sql: "[ExpectedQuantity] IS NULL OR [SourceNurseryBatchId] IS NOT NULL OR [SourceSeedLotLineId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_NurseryAction",
                table: "WorkDayPlans",
                sql: "[NurseryAction] IS NULL OR ([Kind] = 'Nursery' AND [NurseryAction] IN ('Start', 'Care', 'Complete'))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_NurseryActionBatch",
                table: "WorkDayPlans",
                sql: "[NurseryAction] IS NULL OR [NurseryAction] = 'Start' OR [NurseryBatchId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_SourceBatch",
                table: "WorkDayPlans",
                sql: "[SourceNurseryBatchId] IS NULL OR ([Kind] = 'Seeding' AND [ExpectedQuantity] > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_SourceSeedLot",
                table: "WorkDayPlans",
                sql: "[SourceSeedLotLineId] IS NULL OR ([Kind] = 'Nursery' AND [NurseryAction] = 'Start' AND [ExpectedQuantity] > 0)");

            migrationBuilder.AddForeignKey(
                name: "FK_WorkDayPlans_PurchaseReceiptLines_SourceSeedLotLineId",
                table: "WorkDayPlans",
                column: "SourceSeedLotLineId",
                principalTable: "PurchaseReceiptLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WorkDayPlans_PurchaseReceiptLines_SourceSeedLotLineId",
                table: "WorkDayPlans");

            migrationBuilder.DropIndex(
                name: "IX_WorkDayPlans_SourceSeedLotLineId",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_ExpectedQuantity",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_NurseryAction",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_NurseryActionBatch",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_SourceBatch",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_SourceSeedLot",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "NurseryAction",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "SourceSeedLotLineId",
                table: "WorkDayPlans");

            // The older check wants a quantity only with a source batch: a Nursery Start plan's quantity goes with its seed lot.
            migrationBuilder.Sql("UPDATE [WorkDayPlans] SET [ExpectedQuantity] = NULL WHERE [SourceNurseryBatchId] IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_SourceBatch",
                table: "WorkDayPlans",
                sql: "([SourceNurseryBatchId] IS NULL AND [ExpectedQuantity] IS NULL) OR ([Kind] = 'Seeding' AND [SourceNurseryBatchId] IS NOT NULL AND [ExpectedQuantity] > 0)");
        }
    }
}
