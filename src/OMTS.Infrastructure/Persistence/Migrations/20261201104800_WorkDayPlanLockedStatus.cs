using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkDayPlanLockedStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Status",
                table: "WorkDayPlans");

            migrationBuilder.AddColumn<Guid>(
                name: "SessionPlanId",
                table: "Attendances",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Status",
                table: "WorkDayPlans",
                sql: "[Status] IN ('Staffing', 'Ready', 'Locked', 'InProgress', 'Completed', 'Cancelled')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Status",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "SessionPlanId",
                table: "Attendances");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Status",
                table: "WorkDayPlans",
                sql: "[Status] IN ('Staffing', 'Ready', 'InProgress', 'Completed', 'Cancelled')");
        }
    }
}
