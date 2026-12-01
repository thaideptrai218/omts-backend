using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HarvestLotCageDisputes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HarvestLotCageDisputes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Round = table.Column<int>(type: "int", nullable: false),
                    CageNumber = table.Column<int>(type: "int", nullable: false),
                    CooperativeKg = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    TraderKg = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    TraderNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReportedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReportedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Answer = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    AnswerKg = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    AnswerNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    AnsweredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    AnsweredByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestLotCageDisputes", x => x.Id);
                    table.CheckConstraint("CK_HarvestLotCageDispute_CageNumber", "[CageNumber] >= 1");
                    table.CheckConstraint("CK_HarvestLotCageDispute_Round", "[Round] >= 1");
                    table.CheckConstraint("CK_HarvestLotCageDispute_TraderKg", "[TraderKg] > 0");
                    table.ForeignKey(
                        name: "FK_HarvestLotCageDisputes_Accounts_AnsweredByAccountId",
                        column: x => x.AnsweredByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotCageDisputes_Accounts_ReportedByAccountId",
                        column: x => x.ReportedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotCageDisputes_HarvestLots_LotId",
                        column: x => x.LotId,
                        principalTable: "HarvestLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCageDisputes_AnsweredByAccountId",
                table: "HarvestLotCageDisputes",
                column: "AnsweredByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCageDisputes_LotId_Round_CageNumber",
                table: "HarvestLotCageDisputes",
                columns: new[] { "LotId", "Round", "CageNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCageDisputes_ReportedByAccountId",
                table: "HarvestLotCageDisputes",
                column: "ReportedByAccountId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HarvestLotCageDisputes");
        }
    }
}
