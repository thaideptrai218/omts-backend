using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Puts the crews of the seeding sessions, the nursery batches and the harvest lots (SeedingRecordEmployees, NurseryRecordEmployees, HarvestRecordEmployees)
    /// in one table, RecordEmployees, told apart by RecordType, each kind with its own foreign key. Hand-written: the scaffold dropped two of the tables without
    /// copying them. The old rows had no id of their own (their key was the record and the employee), so every row gets a new one; Down copies each kind back.
    /// </summary>
    public partial class OneRecordEmployeesTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "RecordEmployees",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RecordType = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    SeedingRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NurseryBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    HarvestLotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RecordEmployees", x => x.Id);
                    table.CheckConstraint("CK_RecordEmployees_Record", "([RecordType] = N'Seeding' AND [SeedingRecordId] IS NOT NULL AND [NurseryBatchId] IS NULL AND [HarvestLotId] IS NULL) OR ([RecordType] = N'Nursery' AND [NurseryBatchId] IS NOT NULL AND [SeedingRecordId] IS NULL AND [HarvestLotId] IS NULL) OR ([RecordType] = N'Harvest' AND [HarvestLotId] IS NOT NULL AND [SeedingRecordId] IS NULL AND [NurseryBatchId] IS NULL)");
                    table.ForeignKey(
                        name: "FK_RecordEmployees_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecordEmployees_HarvestLots_HarvestLotId",
                        column: x => x.HarvestLotId,
                        principalTable: "HarvestLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecordEmployees_NurseryBatches_NurseryBatchId",
                        column: x => x.NurseryBatchId,
                        principalTable: "NurseryBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_RecordEmployees_SeedingRecords_SeedingRecordId",
                        column: x => x.SeedingRecordId,
                        principalTable: "SeedingRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // The old tables are locked so no crew is written between the copy and the drop.
            migrationBuilder.Sql("""
                INSERT INTO [RecordEmployees] ([Id], [RecordType], [SeedingRecordId], [EmployeeId])
                SELECT NEWID(), N'Seeding', [SeedingRecordId], [EmployeeId] FROM [SeedingRecordEmployees] WITH (TABLOCKX, HOLDLOCK);
                INSERT INTO [RecordEmployees] ([Id], [RecordType], [NurseryBatchId], [EmployeeId])
                SELECT NEWID(), N'Nursery', [NurseryBatchId], [EmployeeId] FROM [NurseryRecordEmployees] WITH (TABLOCKX, HOLDLOCK);
                INSERT INTO [RecordEmployees] ([Id], [RecordType], [HarvestLotId], [EmployeeId])
                SELECT NEWID(), N'Harvest', [LotId], [EmployeeId] FROM [HarvestRecordEmployees] WITH (TABLOCKX, HOLDLOCK);
                """);

            migrationBuilder.DropTable(
                name: "SeedingRecordEmployees");

            migrationBuilder.DropTable(
                name: "NurseryRecordEmployees");

            migrationBuilder.DropTable(
                name: "HarvestRecordEmployees");

            migrationBuilder.CreateIndex(
                name: "IX_RecordEmployees_EmployeeId",
                table: "RecordEmployees",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_RecordEmployees_HarvestLotId_EmployeeId",
                table: "RecordEmployees",
                columns: new[] { "HarvestLotId", "EmployeeId" },
                unique: true,
                filter: "[HarvestLotId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RecordEmployees_NurseryBatchId_EmployeeId",
                table: "RecordEmployees",
                columns: new[] { "NurseryBatchId", "EmployeeId" },
                unique: true,
                filter: "[NurseryBatchId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_RecordEmployees_SeedingRecordId_EmployeeId",
                table: "RecordEmployees",
                columns: new[] { "SeedingRecordId", "EmployeeId" },
                unique: true,
                filter: "[SeedingRecordId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SeedingRecordEmployees",
                columns: table => new
                {
                    SeedingRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeedingRecordEmployees", x => new { x.SeedingRecordId, x.EmployeeId });
                    table.ForeignKey(
                        name: "FK_SeedingRecordEmployees_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SeedingRecordEmployees_SeedingRecords_SeedingRecordId",
                        column: x => x.SeedingRecordId,
                        principalTable: "SeedingRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NurseryRecordEmployees",
                columns: table => new
                {
                    NurseryBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NurseryRecordEmployees", x => new { x.NurseryBatchId, x.EmployeeId });
                    table.ForeignKey(
                        name: "FK_NurseryRecordEmployees_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_NurseryRecordEmployees_NurseryBatches_NurseryBatchId",
                        column: x => x.NurseryBatchId,
                        principalTable: "NurseryBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HarvestRecordEmployees",
                columns: table => new
                {
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestRecordEmployees", x => new { x.LotId, x.EmployeeId });
                    table.ForeignKey(
                        name: "FK_HarvestRecordEmployees_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestRecordEmployees_HarvestLots_LotId",
                        column: x => x.LotId,
                        principalTable: "HarvestLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO [SeedingRecordEmployees] ([SeedingRecordId], [EmployeeId])
                SELECT [SeedingRecordId], [EmployeeId] FROM [RecordEmployees] WITH (TABLOCKX, HOLDLOCK) WHERE [RecordType] = N'Seeding';
                INSERT INTO [NurseryRecordEmployees] ([NurseryBatchId], [EmployeeId])
                SELECT [NurseryBatchId], [EmployeeId] FROM [RecordEmployees] WHERE [RecordType] = N'Nursery';
                INSERT INTO [HarvestRecordEmployees] ([LotId], [EmployeeId])
                SELECT [HarvestLotId], [EmployeeId] FROM [RecordEmployees] WHERE [RecordType] = N'Harvest';
                """);

            migrationBuilder.DropTable(
                name: "RecordEmployees");

            migrationBuilder.CreateIndex(
                name: "IX_SeedingRecordEmployees_EmployeeId",
                table: "SeedingRecordEmployees",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_NurseryRecordEmployees_EmployeeId",
                table: "NurseryRecordEmployees",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestRecordEmployees_EmployeeId",
                table: "HarvestRecordEmployees",
                column: "EmployeeId");
        }
    }
}
