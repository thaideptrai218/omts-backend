using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceSessionLocation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ScanAttemptId",
                table: "EmployeeRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "AttendanceGpsAllowanceMeters",
                table: "Cooperatives",
                type: "int",
                nullable: false,
                defaultValue: 50);

            migrationBuilder.AddColumn<int>(
                name: "AttendanceRadiusMeters",
                table: "Cooperatives",
                type: "int",
                nullable: false,
                defaultValue: 150);

            migrationBuilder.AddColumn<bool>(
                name: "AttendanceRequireLocation",
                table: "Cooperatives",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "AttendanceSessionMinutes",
                table: "Cooperatives",
                type: "int",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.CreateTable(
                name: "AttendanceSessions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkDayPlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsCheckIn = table.Column<bool>(type: "bit", nullable: false),
                    OpenedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OpenedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    OriginLatitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: true),
                    OriginLongitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: true),
                    AccuracyMeters = table.Column<int>(type: "int", nullable: true),
                    LocationSource = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    RadiusMeters = table.Column<int>(type: "int", nullable: false),
                    GpsAllowanceMeters = table.Column<int>(type: "int", nullable: false),
                    RequireLocation = table.Column<bool>(type: "bit", nullable: false),
                    ClosedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceSessions", x => x.Id);
                    table.CheckConstraint("CK_AttendanceSessions_GpsAllowance", "[GpsAllowanceMeters] >= 0");
                    table.CheckConstraint("CK_AttendanceSessions_Origin", "([OriginLatitude] IS NULL AND [OriginLongitude] IS NULL) OR ([OriginLatitude] BETWEEN -90 AND 90 AND [OriginLongitude] BETWEEN -180 AND 180)");
                    table.CheckConstraint("CK_AttendanceSessions_Period", "[ExpiresAt] > [OpenedAt]");
                    table.CheckConstraint("CK_AttendanceSessions_Radius", "[RadiusMeters] >= 1");
                    table.ForeignKey(
                        name: "FK_AttendanceSessions_Accounts_OpenedByAccountId",
                        column: x => x.OpenedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AttendanceSessions_WorkDayPlans_WorkDayPlanId",
                        column: x => x.WorkDayPlanId,
                        principalTable: "WorkDayPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AttendanceScanAttempts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SessionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkDayPlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsCheckIn = table.Column<bool>(type: "bit", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Latitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: true),
                    Longitude = table.Column<decimal>(type: "decimal(9,6)", precision: 9, scale: 6, nullable: true),
                    DistanceMeters = table.Column<int>(type: "int", nullable: true),
                    DeviceHash = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ZaloUserId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    Outcome = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ReasonCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceScanAttempts", x => x.Id);
                    table.CheckConstraint("CK_AttendanceScanAttempts_Outcome", "[Outcome] IN ('Accepted', 'Refused')");
                    table.CheckConstraint("CK_AttendanceScanAttempts_Reason", "([Outcome] = 'Accepted' AND [ReasonCode] IS NULL) OR ([Outcome] = 'Refused' AND [ReasonCode] IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_AttendanceScanAttempts_AttendanceSessions_SessionId",
                        column: x => x.SessionId,
                        principalTable: "AttendanceSessions",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AttendanceScanAttempts_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AttendanceScanAttempts_WorkDayPlans_WorkDayPlanId",
                        column: x => x.WorkDayPlanId,
                        principalTable: "WorkDayPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_EmployeeRequests_ScanAttempt",
                table: "EmployeeRequests",
                column: "ScanAttemptId",
                unique: true,
                filter: "[ScanAttemptId] IS NOT NULL AND [StatusId] <> 3804");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Cooperative_AttendanceGpsAllowanceMeters",
                table: "Cooperatives",
                sql: "[AttendanceGpsAllowanceMeters] BETWEEN 0 AND 100");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Cooperative_AttendanceRadiusMeters",
                table: "Cooperatives",
                sql: "[AttendanceRadiusMeters] BETWEEN 10 AND 5000");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Cooperative_AttendanceSessionMinutes",
                table: "Cooperatives",
                sql: "[AttendanceSessionMinutes] BETWEEN 1 AND 239");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceScanAttempts_EmployeeId_Date",
                table: "AttendanceScanAttempts",
                columns: new[] { "EmployeeId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceScanAttempts_SessionId",
                table: "AttendanceScanAttempts",
                column: "SessionId");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceScanAttempts_WorkDayPlanId_EmployeeId",
                table: "AttendanceScanAttempts",
                columns: new[] { "WorkDayPlanId", "EmployeeId" });

            migrationBuilder.CreateIndex(
                name: "UX_AttendanceScanAttempts_Session_Device_Accepted",
                table: "AttendanceScanAttempts",
                columns: new[] { "SessionId", "DeviceHash" },
                unique: true,
                filter: "[Outcome] = 'Accepted' AND [DeviceHash] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceSessions_OpenedByAccountId",
                table: "AttendanceSessions",
                column: "OpenedByAccountId");

            migrationBuilder.CreateIndex(
                name: "UX_AttendanceSessions_Plan_Action_Open",
                table: "AttendanceSessions",
                columns: new[] { "WorkDayPlanId", "IsCheckIn" },
                unique: true,
                filter: "[ClosedAt] IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_EmployeeRequests_AttendanceScanAttempts_ScanAttemptId",
                table: "EmployeeRequests",
                column: "ScanAttemptId",
                principalTable: "AttendanceScanAttempts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_EmployeeRequests_AttendanceScanAttempts_ScanAttemptId",
                table: "EmployeeRequests");

            migrationBuilder.DropTable(
                name: "AttendanceScanAttempts");

            migrationBuilder.DropTable(
                name: "AttendanceSessions");

            migrationBuilder.DropIndex(
                name: "UX_EmployeeRequests_ScanAttempt",
                table: "EmployeeRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Cooperative_AttendanceGpsAllowanceMeters",
                table: "Cooperatives");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Cooperative_AttendanceRadiusMeters",
                table: "Cooperatives");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Cooperative_AttendanceSessionMinutes",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "ScanAttemptId",
                table: "EmployeeRequests");

            migrationBuilder.DropColumn(
                name: "AttendanceGpsAllowanceMeters",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "AttendanceRadiusMeters",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "AttendanceRequireLocation",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "AttendanceSessionMinutes",
                table: "Cooperatives");
        }
    }
}
