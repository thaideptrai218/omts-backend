using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceSetupWorkShiftsAndPlanKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "WorkShiftId",
                table: "WorkDayPlans",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlanKind",
                table: "JobTypes",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HoursCounted",
                table: "AttendanceSettingsVersions",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                defaultValue: "Actual");

            migrationBuilder.CreateTable(
                name: "AttendanceTiers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    VersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FromMinutes = table.Column<int>(type: "int", nullable: false),
                    ToMinutes = table.Column<int>(type: "int", nullable: true),
                    Shifts = table.Column<decimal>(type: "decimal(5,1)", precision: 5, scale: 1, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceTiers", x => x.Id);
                    table.CheckConstraint("CK_AttendanceTiers_Minutes", "[FromMinutes] >= 0 AND ([ToMinutes] IS NULL OR [ToMinutes] > [FromMinutes])");
                    table.CheckConstraint("CK_AttendanceTiers_Shifts", "[Shifts] > 0");
                    table.ForeignKey(
                        name: "FK_AttendanceTiers_AttendanceSettingsVersions_VersionId",
                        column: x => x.VersionId,
                        principalTable: "AttendanceSettingsVersions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WorkShifts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Start = table.Column<TimeOnly>(type: "time", nullable: false),
                    End = table.Column<TimeOnly>(type: "time", nullable: false),
                    BreakMinutes = table.Column<int>(type: "int", nullable: false),
                    CheckInFrom = table.Column<TimeOnly>(type: "time", nullable: false),
                    CheckInTo = table.Column<TimeOnly>(type: "time", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkShifts", x => x.Id);
                    table.CheckConstraint("CK_WorkShifts_Break", "[BreakMinutes] >= 0 AND [BreakMinutes] <= 480");
                });

            migrationBuilder.CreateTable(
                name: "WorkShiftZones",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkShiftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ZoneId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WorkShiftZones", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WorkShiftZones_FarmingZones_ZoneId",
                        column: x => x.ZoneId,
                        principalTable: "FarmingZones",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WorkShiftZones_WorkShifts_WorkShiftId",
                        column: x => x.WorkShiftId,
                        principalTable: "WorkShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WorkDayPlans_WorkShiftId",
                table: "WorkDayPlans",
                column: "WorkShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_JobTypes_PlanKind",
                table: "JobTypes",
                column: "PlanKind",
                unique: true,
                filter: "[PlanKind] IS NOT NULL AND [StatusId] = 101");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JobTypes_PlanKind",
                table: "JobTypes",
                sql: "[PlanKind] IS NULL OR [PlanKind] IN ('Harvest', 'Nursery', 'Seeding')");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceTiers_VersionId_FromMinutes",
                table: "AttendanceTiers",
                columns: new[] { "VersionId", "FromMinutes" });

            migrationBuilder.CreateIndex(
                name: "IX_WorkShifts_Name",
                table: "WorkShifts",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkShiftZones_WorkShiftId_ZoneId",
                table: "WorkShiftZones",
                columns: new[] { "WorkShiftId", "ZoneId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WorkShiftZones_ZoneId",
                table: "WorkShiftZones",
                column: "ZoneId");

            migrationBuilder.AddForeignKey(
                name: "FK_WorkDayPlans_WorkShifts_WorkShiftId",
                table: "WorkDayPlans",
                column: "WorkShiftId",
                principalTable: "WorkShifts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Each saved version keeps counting the way it did: its "shift minutes and tolerance" become hours to công rows in half-công steps. Half công k starts at
            // ceil(k * shiftMinutes / 2) - tolerance minutes, from 1 up to the last start that is within 12 hours (AttendanceTierRules.Convert); the last row has no upper end.
            migrationBuilder.Sql(@"
WITH n AS (SELECT TOP (60) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS k FROM sys.all_objects),
r AS (
    SELECT v.Id AS VersionId, n.k,
           CASE WHEN ((n.k * v.ShiftMinutes + 1) / 2 - v.ShiftToleranceMinutes) < 0 THEN 0 ELSE ((n.k * v.ShiftMinutes + 1) / 2 - v.ShiftToleranceMinutes) END AS FromMinutes
    FROM AttendanceSettingsVersions v CROSS JOIN n
),
kept AS (SELECT VersionId, k, FromMinutes FROM r WHERE k = 1 OR FromMinutes <= 720)
INSERT INTO AttendanceTiers (Id, VersionId, FromMinutes, ToMinutes, Shifts, CreatedAt)
SELECT NEWID(), a.VersionId, a.FromMinutes,
       (SELECT b.FromMinutes FROM kept b WHERE b.VersionId = a.VersionId AND b.k = a.k + 1),
       a.k * 0.5, SYSDATETIMEOFFSET()
FROM kept a;");

            // The job types the plans found by name get their kind, and the plans of a kind store the job type of it.
            foreach (var statement in OMTS.Application.Features.Labor.JobTypePlanKindBackfill.Statements())
            {
                migrationBuilder.Sql(statement);
            }

            migrationBuilder.DropCheckConstraint(
                name: "CK_AttendanceSettingsVersions_Shift",
                table: "AttendanceSettingsVersions");

            migrationBuilder.DropColumn(
                name: "ShiftMinutes",
                table: "AttendanceSettingsVersions");

            migrationBuilder.DropColumn(
                name: "ShiftToleranceMinutes",
                table: "AttendanceSettingsVersions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_WorkDayPlans_WorkShifts_WorkShiftId",
                table: "WorkDayPlans");

            migrationBuilder.DropTable(
                name: "AttendanceTiers");

            migrationBuilder.DropTable(
                name: "WorkShiftZones");

            migrationBuilder.DropTable(
                name: "WorkShifts");

            migrationBuilder.DropIndex(
                name: "IX_WorkDayPlans_WorkShiftId",
                table: "WorkDayPlans");

            migrationBuilder.DropIndex(
                name: "IX_JobTypes_PlanKind",
                table: "JobTypes");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JobTypes_PlanKind",
                table: "JobTypes");

            migrationBuilder.DropColumn(
                name: "WorkShiftId",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "PlanKind",
                table: "JobTypes");

            migrationBuilder.DropColumn(
                name: "HoursCounted",
                table: "AttendanceSettingsVersions");

            migrationBuilder.AddColumn<int>(
                name: "ShiftMinutes",
                table: "AttendanceSettingsVersions",
                type: "int",
                nullable: false,
                defaultValue: 180);

            migrationBuilder.AddColumn<int>(
                name: "ShiftToleranceMinutes",
                table: "AttendanceSettingsVersions",
                type: "int",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddCheckConstraint(
                name: "CK_AttendanceSettingsVersions_Shift",
                table: "AttendanceSettingsVersions",
                sql: "[ShiftMinutes] BETWEEN 30 AND 720 AND [ShiftToleranceMinutes] >= 0 AND [ShiftToleranceMinutes] * 2 <= [ShiftMinutes]");
        }
    }
}
