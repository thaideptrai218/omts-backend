using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Puts the hourly rates (PayRates) and the shift rates (ShiftRates) of the job types in one table, JobTypeRates, told apart by Kind (Hour, Shift) with
    /// the amount of both in Amount. Hand-written: the scaffold dropped PayRates without copying it. ShiftRates is renamed in place and PayRates copied in,
    /// keeping every Id; Down copies the hourly rates back. RowVersion is new for the copied rows, as a rowversion cannot be written.
    /// </summary>
    public partial class OneJobTypeRatesTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No rate is written while the two tables become one.
            migrationBuilder.Sql("""
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [PayRates] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [ShiftRates] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRates_Accounts_EnteredByAccountId",
                table: "ShiftRates");

            migrationBuilder.DropForeignKey(
                name: "FK_ShiftRates_JobTypes_JobTypeId",
                table: "ShiftRates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ShiftRates",
                table: "ShiftRates");

            migrationBuilder.DropIndex(
                name: "IX_ShiftRates_JobTypeId_EffectiveFrom",
                table: "ShiftRates");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ShiftRates_Amount",
                table: "ShiftRates");

            migrationBuilder.RenameTable(
                name: "ShiftRates",
                newName: "JobTypeRates");

            migrationBuilder.RenameIndex(
                name: "IX_ShiftRates_EnteredByAccountId",
                table: "JobTypeRates",
                newName: "IX_JobTypeRates_EnteredByAccountId");

            migrationBuilder.AlterColumn<decimal>(
                name: "Amount",
                table: "JobTypeRates",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,0)",
                oldPrecision: 18);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "JobTypeRates",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.Sql("UPDATE [JobTypeRates] SET [Kind] = N'Shift';");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "JobTypeRates",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(10)",
                oldMaxLength: 10,
                oldNullable: true);

            migrationBuilder.Sql("""
                INSERT INTO [JobTypeRates] ([Id], [JobTypeId], [Kind], [Amount], [EffectiveFrom], [EnteredByAccountId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [JobTypeId], N'Hour', [HourlyRate], [EffectiveFrom], [EnteredByAccountId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy]
                FROM [PayRates];
                """);

            migrationBuilder.DropTable(
                name: "PayRates");

            migrationBuilder.AddPrimaryKey(
                name: "PK_JobTypeRates",
                table: "JobTypeRates",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_JobTypeRates_JobTypeId_Kind_EffectiveFrom",
                table: "JobTypeRates",
                columns: new[] { "JobTypeId", "Kind", "EffectiveFrom" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_JobTypeRates_Amount",
                table: "JobTypeRates",
                sql: "[Amount] IS NOT NULL AND [Amount] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_JobTypeRates_Kind",
                table: "JobTypeRates",
                sql: "[Kind] IN (N'Hour', N'Shift')");

            migrationBuilder.AddForeignKey(
                name: "FK_JobTypeRates_Accounts_EnteredByAccountId",
                table: "JobTypeRates",
                column: "EnteredByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_JobTypeRates_JobTypes_JobTypeId",
                table: "JobTypeRates",
                column: "JobTypeId",
                principalTable: "JobTypes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DECLARE @locked int; IF EXISTS (SELECT 1 FROM [JobTypeRates] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;");

            migrationBuilder.CreateTable(
                name: "PayRates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    JobTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EffectiveFrom = table.Column<DateOnly>(type: "date", nullable: false),
                    EnteredByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    HourlyRate = table.Column<decimal>(type: "decimal(18,0)", precision: 18, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PayRates", x => x.Id);
                    table.CheckConstraint("CK_PayRates_HourlyRate", "[HourlyRate] > 0");
                    table.ForeignKey(
                        name: "FK_PayRates_Accounts_EnteredByAccountId",
                        column: x => x.EnteredByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PayRates_JobTypes_JobTypeId",
                        column: x => x.JobTypeId,
                        principalTable: "JobTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO [PayRates] ([Id], [JobTypeId], [HourlyRate], [EffectiveFrom], [EnteredByAccountId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [JobTypeId], [Amount], [EffectiveFrom], [EnteredByAccountId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy]
                FROM [JobTypeRates] WHERE [Kind] = N'Hour';
                DELETE FROM [JobTypeRates] WHERE [Kind] = N'Hour';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_PayRates_EnteredByAccountId",
                table: "PayRates",
                column: "EnteredByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_PayRates_JobTypeId_EffectiveFrom",
                table: "PayRates",
                columns: new[] { "JobTypeId", "EffectiveFrom" },
                unique: true);

            migrationBuilder.DropForeignKey(
                name: "FK_JobTypeRates_Accounts_EnteredByAccountId",
                table: "JobTypeRates");

            migrationBuilder.DropForeignKey(
                name: "FK_JobTypeRates_JobTypes_JobTypeId",
                table: "JobTypeRates");

            migrationBuilder.DropPrimaryKey(
                name: "PK_JobTypeRates",
                table: "JobTypeRates");

            migrationBuilder.DropIndex(
                name: "IX_JobTypeRates_JobTypeId_Kind_EffectiveFrom",
                table: "JobTypeRates");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JobTypeRates_Amount",
                table: "JobTypeRates");

            migrationBuilder.DropCheckConstraint(
                name: "CK_JobTypeRates_Kind",
                table: "JobTypeRates");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "JobTypeRates");

            migrationBuilder.RenameTable(
                name: "JobTypeRates",
                newName: "ShiftRates");

            migrationBuilder.RenameIndex(
                name: "IX_JobTypeRates_EnteredByAccountId",
                table: "ShiftRates",
                newName: "IX_ShiftRates_EnteredByAccountId");

            migrationBuilder.AlterColumn<decimal>(
                name: "Amount",
                table: "ShiftRates",
                type: "decimal(18,0)",
                precision: 18,
                nullable: false,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,0)",
                oldPrecision: 18,
                oldScale: 0,
                oldNullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_ShiftRates",
                table: "ShiftRates",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_ShiftRates_JobTypeId_EffectiveFrom",
                table: "ShiftRates",
                columns: new[] { "JobTypeId", "EffectiveFrom" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShiftRates_Amount",
                table: "ShiftRates",
                sql: "[Amount] > 0");

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRates_Accounts_EnteredByAccountId",
                table: "ShiftRates",
                column: "EnteredByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ShiftRates_JobTypes_JobTypeId",
                table: "ShiftRates",
                column: "JobTypeId",
                principalTable: "JobTypes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
