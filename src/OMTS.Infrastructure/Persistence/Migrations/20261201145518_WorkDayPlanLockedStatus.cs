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

            migrationBuilder.CreateTable(
                name: "ZnsCredentials",
                columns: table => new
                {
                    Key = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    AccessToken = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    AccessTokenExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RefreshToken = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AuthFailureNotifiedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RejectedRefreshTokenHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ZnsCredentials", x => x.Key);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Status",
                table: "WorkDayPlans",
                sql: "[Status] IN ('Staffing', 'Ready', 'Locked', 'InProgress', 'Completed', 'Cancelled')");

            // One-time data step: a plan that is Ready for today or a later day (business date, UTC+7) was staffed before the lock step existed and its people were told it was set, so it becomes Locked
            // and its attendance code and the hand-out of its harvest plan keep working. Plans of past days are left as they are.
            migrationBuilder.Sql("UPDATE [WorkDayPlans] SET [Status] = 'Locked' WHERE [Status] = 'Ready' AND [WorkDate] >= CAST(DATEADD(HOUR, 7, SYSUTCDATETIME()) AS date)");
        }

        /// <summary>
        /// Down is lossy: plans that are Locked go back to Ready (the lock is forgotten, whether the data step of Up or a person made it), <c>Attendances.SessionPlanId</c> is dropped (the plan a day's latest
        /// session was checked in on is read from the job periods again) and the stored ZNS credentials are dropped (put the refresh token back in the configuration). Assignments that a second plan of a day
        /// made stay as they are.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ZnsCredentials");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Status",
                table: "WorkDayPlans");

            migrationBuilder.Sql("UPDATE [WorkDayPlans] SET [Status] = 'Ready' WHERE [Status] = 'Locked'");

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
