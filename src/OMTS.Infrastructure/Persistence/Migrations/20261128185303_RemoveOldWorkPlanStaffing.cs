using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveOldWorkPlanStaffing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old roster and line crews are dropped for good. Refuse to run while an open harvest plan still has a line without its work-day plan, or an assignment of such a line that is not linked to one:
            // the one-time step of the previous release (seed --bootstrap) has not moved that data yet, and dropping now would lose the people chosen.
            migrationBuilder.Sql(@"
IF EXISTS (
    SELECT 1 FROM [HarvestPlanLines] l
    JOIN [HarvestPlans] p ON p.[Id] = l.[PlanId]
    WHERE p.[StatusId] IN (4201, 4202, 4203, 4206, 4207)
      AND NOT EXISTS (SELECT 1 FROM [WorkDayPlans] w WHERE w.[HarvestPlanLineId] = l.[Id]))
   OR EXISTS (
    SELECT 1 FROM [WorkAssignments] a
    JOIN [HarvestPlanLines] l ON l.[Id] = a.[HarvestPlanLineId]
    JOIN [HarvestPlans] p ON p.[Id] = l.[PlanId]
    WHERE p.[StatusId] IN (4201, 4202, 4203, 4206, 4207) AND a.[WorkDayPlanId] IS NULL)
    THROW 51000, 'Open harvest plans still have people that are not on work-day plans. Run the previous release with seed --bootstrap before this migration.', 1;");

            migrationBuilder.DropForeignKey(
                name: "FK_WorkAssignments_HarvestPlanLines_HarvestPlanLineId",
                table: "WorkAssignments");

            migrationBuilder.DropTable(
                name: "HarvestPlanStaffMembers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Response",
                table: "WorkDayPlans");

            migrationBuilder.DropIndex(
                name: "IX_WorkAssignments_HarvestPlanLineId",
                table: "WorkAssignments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestPlan_RequiredPeople",
                table: "HarvestPlans");

            migrationBuilder.DropColumn(
                name: "Approved",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "RespondedAt",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "ResponseReason",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "HarvestPlanLineId",
                table: "WorkAssignments");

            migrationBuilder.DropColumn(
                name: "RequiredPeople",
                table: "HarvestPlans");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Approved",
                table: "WorkDayPlans",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RespondedAt",
                table: "WorkDayPlans",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponseReason",
                table: "WorkDayPlans",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "HarvestPlanLineId",
                table: "WorkAssignments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RequiredPeople",
                table: "HarvestPlans",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HarvestPlanStaffMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConfirmedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    InvitedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RespondedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    State = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestPlanStaffMembers", x => x.Id);
                    table.CheckConstraint("CK_HarvestPlanStaffMember_ManualReason", "[State] <> 'ConfirmedManually' OR ([Reason] IS NOT NULL AND [ConfirmedByAccountId] IS NOT NULL)");
                    table.CheckConstraint("CK_HarvestPlanStaffMember_State", "[State] IN ('Invited', 'Confirmed', 'ConfirmedManually', 'Declined', 'External')");
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_Accounts_AddedByAccountId",
                        column: x => x.AddedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_Accounts_ConfirmedByAccountId",
                        column: x => x.ConfirmedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_HarvestPlans_PlanId",
                        column: x => x.PlanId,
                        principalTable: "HarvestPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Response",
                table: "WorkDayPlans",
                sql: "([Approved] IS NULL AND [RespondedAt] IS NULL) OR ([Approved] IS NOT NULL AND [RespondedAt] IS NOT NULL AND ([Approved] = 1 OR ([ResponseReason] IS NOT NULL AND LEN(LTRIM(RTRIM([ResponseReason]))) > 0)))");

            migrationBuilder.CreateIndex(
                name: "IX_WorkAssignments_HarvestPlanLineId",
                table: "WorkAssignments",
                column: "HarvestPlanLineId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestPlan_RequiredPeople",
                table: "HarvestPlans",
                sql: "[RequiredPeople] IS NULL OR [RequiredPeople] BETWEEN 1 AND 500");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_AddedByAccountId",
                table: "HarvestPlanStaffMembers",
                column: "AddedByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_ConfirmedByAccountId",
                table: "HarvestPlanStaffMembers",
                column: "ConfirmedByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_EmployeeId_State",
                table: "HarvestPlanStaffMembers",
                columns: new[] { "EmployeeId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_PlanId_EmployeeId",
                table: "HarvestPlanStaffMembers",
                columns: new[] { "PlanId", "EmployeeId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_WorkAssignments_HarvestPlanLines_HarvestPlanLineId",
                table: "WorkAssignments",
                column: "HarvestPlanLineId",
                principalTable: "HarvestPlanLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
