using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Puts the trader's cages (HarvestLotTraderCages) in the table of the cooperative's cages, HarvestLotCages, told apart by Side (Cooperative, Trader). Hand-written:
    /// the scaffold dropped HarvestLotTraderCages without copying it. The cooperative's table stays in place and the trader's cages are copied in, keeping every Id;
    /// a cage number is now unique per sheet and side. Down copies the trader's cages back.
    /// </summary>
    public partial class OneHarvestCagesTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No cage is weighed while the two tables become one.
            migrationBuilder.Sql("""
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [HarvestLotCages] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [HarvestLotTraderCages] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCages_SheetId_Number",
                table: "HarvestLotCages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestLotCage_Kg",
                table: "HarvestLotCages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestLotCage_Number",
                table: "HarvestLotCages");

            migrationBuilder.AddColumn<string>(
                name: "Side",
                table: "HarvestLotCages",
                type: "nvarchar(12)",
                maxLength: 12,
                nullable: true);

            migrationBuilder.Sql("UPDATE [HarvestLotCages] SET [Side] = N'Cooperative';");

            migrationBuilder.AlterColumn<string>(
                name: "Side",
                table: "HarvestLotCages",
                type: "nvarchar(12)",
                maxLength: 12,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(12)",
                oldMaxLength: 12,
                oldNullable: true);

            migrationBuilder.Sql("""
                INSERT INTO [HarvestLotCages] ([Id], [LotId], [SheetId], [Side], [Number], [ProductId], [Kg], [WeighedAt], [WeighedByAccountId], [ClientOperationId])
                SELECT [Id], [LotId], [SheetId], N'Trader', [Number], NULL, [Kg], [WeighedAt], [WeighedByAccountId], [ClientOperationId]
                FROM [HarvestLotTraderCages];
                """);

            migrationBuilder.DropTable(
                name: "HarvestLotTraderCages");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCages_SheetId_Side_Number",
                table: "HarvestLotCages",
                columns: new[] { "SheetId", "Side", "Number" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestLotCages_Kg",
                table: "HarvestLotCages",
                sql: "[Kg] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestLotCages_Number",
                table: "HarvestLotCages",
                sql: "[Number] >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestLotCages_Side",
                table: "HarvestLotCages",
                sql: "[Side] IN (N'Cooperative', N'Trader')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestLotCages_TraderProduct",
                table: "HarvestLotCages",
                sql: "[Side] = N'Cooperative' OR [ProductId] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DECLARE @locked int; IF EXISTS (SELECT 1 FROM [HarvestLotCages] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;");

            migrationBuilder.CreateTable(
                name: "HarvestLotTraderCages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SheetId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClientOperationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Kg = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    WeighedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    WeighedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestLotTraderCages", x => x.Id);
                    table.CheckConstraint("CK_HarvestLotTraderCage_Kg", "[Kg] > 0");
                    table.CheckConstraint("CK_HarvestLotTraderCage_Number", "[Number] >= 1");
                    table.ForeignKey(
                        name: "FK_HarvestLotTraderCages_Accounts_WeighedByAccountId",
                        column: x => x.WeighedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotTraderCages_HarvestLotWeighingSheets_SheetId",
                        column: x => x.SheetId,
                        principalTable: "HarvestLotWeighingSheets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotTraderCages_HarvestLots_LotId",
                        column: x => x.LotId,
                        principalTable: "HarvestLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO [HarvestLotTraderCages] ([Id], [LotId], [SheetId], [Number], [Kg], [WeighedAt], [WeighedByAccountId], [ClientOperationId])
                SELECT [Id], [LotId], [SheetId], [Number], [Kg], [WeighedAt], [WeighedByAccountId], [ClientOperationId]
                FROM [HarvestLotCages] WHERE [Side] = N'Trader';
                DELETE FROM [HarvestLotCages] WHERE [Side] = N'Trader';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotTraderCages_ClientOperationId",
                table: "HarvestLotTraderCages",
                column: "ClientOperationId",
                unique: true,
                filter: "[ClientOperationId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotTraderCages_LotId",
                table: "HarvestLotTraderCages",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotTraderCages_SheetId_Number",
                table: "HarvestLotTraderCages",
                columns: new[] { "SheetId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotTraderCages_WeighedByAccountId",
                table: "HarvestLotTraderCages",
                column: "WeighedByAccountId");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCages_SheetId_Side_Number",
                table: "HarvestLotCages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestLotCages_Kg",
                table: "HarvestLotCages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestLotCages_Number",
                table: "HarvestLotCages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestLotCages_Side",
                table: "HarvestLotCages");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestLotCages_TraderProduct",
                table: "HarvestLotCages");

            migrationBuilder.DropColumn(
                name: "Side",
                table: "HarvestLotCages");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCages_SheetId_Number",
                table: "HarvestLotCages",
                columns: new[] { "SheetId", "Number" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestLotCage_Kg",
                table: "HarvestLotCages",
                sql: "[Kg] > 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestLotCage_Number",
                table: "HarvestLotCages",
                sql: "[Number] >= 1");
        }
    }
}
