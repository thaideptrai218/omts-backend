using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkDayPlanOnRecords : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WorkDayPlanId",
                table: "SeedingRecords",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WorkDayPlanId",
                table: "NurseryBatches",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SeedingRecords_WorkDayPlanId",
                table: "SeedingRecords",
                column: "WorkDayPlanId");

            migrationBuilder.CreateIndex(
                name: "IX_NurseryBatches_WorkDayPlanId",
                table: "NurseryBatches",
                column: "WorkDayPlanId");

            migrationBuilder.AddForeignKey(
                name: "FK_NurseryBatches_WorkDayPlans_WorkDayPlanId",
                table: "NurseryBatches",
                column: "WorkDayPlanId",
                principalTable: "WorkDayPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SeedingRecords_WorkDayPlans_WorkDayPlanId",
                table: "SeedingRecords",
                column: "WorkDayPlanId",
                principalTable: "WorkDayPlans",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_NurseryBatches_WorkDayPlans_WorkDayPlanId",
                table: "NurseryBatches");

            migrationBuilder.DropForeignKey(
                name: "FK_SeedingRecords_WorkDayPlans_WorkDayPlanId",
                table: "SeedingRecords");

            migrationBuilder.DropIndex(
                name: "IX_SeedingRecords_WorkDayPlanId",
                table: "SeedingRecords");

            migrationBuilder.DropIndex(
                name: "IX_NurseryBatches_WorkDayPlanId",
                table: "NurseryBatches");

            migrationBuilder.DropColumn(
                name: "WorkDayPlanId",
                table: "SeedingRecords");

            migrationBuilder.DropColumn(
                name: "WorkDayPlanId",
                table: "NurseryBatches");
        }
    }
}
