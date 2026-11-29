using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkDayPlanOtherKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Kind",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Place",
                table: "WorkDayPlans");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Kind",
                table: "WorkDayPlans",
                sql: "[Kind] IN ('Harvest', 'Nursery', 'Seeding', 'Other')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_OtherJob",
                table: "WorkDayPlans",
                sql: "[Kind] <> 'Other' OR [JobTypeId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Place",
                table: "WorkDayPlans",
                sql: "([Kind] = 'Nursery' AND [RaftId] IS NULL) OR ([Kind] IN ('Harvest', 'Seeding') AND [RaftId] IS NOT NULL) OR [Kind] = 'Other'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Kind",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_OtherJob",
                table: "WorkDayPlans");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Place",
                table: "WorkDayPlans");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Kind",
                table: "WorkDayPlans",
                sql: "[Kind] IN ('Harvest', 'Nursery', 'Seeding')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Place",
                table: "WorkDayPlans",
                sql: "([Kind] = 'Nursery' AND [RaftId] IS NULL) OR ([Kind] <> 'Nursery' AND [RaftId] IS NOT NULL)");
        }
    }
}
