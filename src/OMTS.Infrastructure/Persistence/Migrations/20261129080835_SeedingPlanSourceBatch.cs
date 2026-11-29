using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeedingPlanSourceBatch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "ExpectedQuantity",
                table: "WorkDayPlans",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SourceNurseryBatchId",
                table: "WorkDayPlans",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkDayPlans_SourceNurseryBatchId",
                table: "WorkDayPlans",
                column: "SourceNurseryBatchId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_SourceBatch",
                table: "WorkDayPlans",
                sql: "([SourceNurseryBatchId] IS NULL AND [ExpectedQuantity] IS NULL) OR ([Kind] = 'Seeding' AND [SourceNurseryBatchId] IS NOT NULL AND [ExpectedQuantity] > 0)");

            migrationBuilder.AddForeignKey(
                name: "FK_WorkDayPlans_NurseryBatches_SourceNurseryBatchId",
                table: "WorkDayPlans",
                column: "SourceNurseryBatchId",
                principalTable: "NurseryBatches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WorkDayPlans_NurseryBatches_SourceNurseryBatchId",
                table: "WorkDayPlans");

            migrationBuilder.DropIndex(
                name: "IX_WorkDayPlans_SourceNurseryBatchId",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_SourceBatch",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "ExpectedQuantity",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "SourceNurseryBatchId",
                table: "WorkDayPlans");
        }
    }
}
