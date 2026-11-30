using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AttendanceSheetAbsences : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AttendanceAbsences",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    WorkDayPlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kind = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    SubstituteEmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceAbsences", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttendanceAbsences_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AttendanceAbsences_Employees_SubstituteEmployeeId",
                        column: x => x.SubstituteEmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AttendanceAbsences_WorkDayPlans_WorkDayPlanId",
                        column: x => x.WorkDayPlanId,
                        principalTable: "WorkDayPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceAbsences_Date",
                table: "AttendanceAbsences",
                column: "Date");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceAbsences_EmployeeId_Date_WorkDayPlanId",
                table: "AttendanceAbsences",
                columns: new[] { "EmployeeId", "Date", "WorkDayPlanId" },
                unique: true,
                filter: "[WorkDayPlanId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceAbsences_SubstituteEmployeeId",
                table: "AttendanceAbsences",
                column: "SubstituteEmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceAbsences_WorkDayPlanId",
                table: "AttendanceAbsences",
                column: "WorkDayPlanId");

            migrationBuilder.CreateIndex(
                name: "UX_AttendanceAbsences_Employee_Date_WholeDay",
                table: "AttendanceAbsences",
                columns: new[] { "EmployeeId", "Date" },
                unique: true,
                filter: "[WorkDayPlanId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttendanceAbsences");
        }
    }
}
