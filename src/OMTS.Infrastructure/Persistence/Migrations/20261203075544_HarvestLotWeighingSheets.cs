using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HarvestLotWeighingSheets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "HarvestLotWeighingSheets",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(126)", maxLength: 126, nullable: false),
                    SalesOrderId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WeighedKg = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    WeighedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    WeighedOn = table.Column<DateOnly>(type: "date", nullable: true),
                    WeighedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WeighingAgreedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    WeighingAgreedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    WeighingAgreedKg = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: true),
                    WeighingAgreedFor = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestLotWeighingSheets", x => x.Id);
                    table.CheckConstraint("CK_HarvestLotWeighingSheet_Number", "[Number] >= 1");
                    table.CheckConstraint("CK_HarvestLotWeighingSheet_WeighedKg", "[WeighedKg] IS NULL OR [WeighedKg] > 0");
                    table.ForeignKey(
                        name: "FK_HarvestLotWeighingSheets_Accounts_WeighedByAccountId",
                        column: x => x.WeighedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotWeighingSheets_Accounts_WeighingAgreedByAccountId",
                        column: x => x.WeighingAgreedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotWeighingSheets_HarvestLots_LotId",
                        column: x => x.LotId,
                        principalTable: "HarvestLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestLotWeighingSheets_SalesOrders_SalesOrderId",
                        column: x => x.SalesOrderId,
                        principalTable: "SalesOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // The sheet of each cage table and of an invoice line is empty until the data below fills it.
            migrationBuilder.AddColumn<Guid>(name: "SheetId", table: "HarvestLotTraderCages", type: "uniqueidentifier", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "SheetId", table: "HarvestLotCages", type: "uniqueidentifier", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "SheetId", table: "HarvestLotCageDisputes", type: "uniqueidentifier", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "WeighingSheetId", table: "SalesInvoiceLines", type: "uniqueidentifier", nullable: true);

            // One sheet, -P1, for every lot: it holds the weighing and the agreement the lot had. It is for the order of the lot's harvest plan when the plan serves exactly one order that is not
            // cancelled (status 4404); a lot outside a plan, or of a plan with no order or several, gets a sheet with no order.
            migrationBuilder.Sql(@"
INSERT INTO [HarvestLotWeighingSheets]
    ([Id], [LotId], [Number], [Code], [SalesOrderId], [WeighedKg], [WeighedAt], [WeighedOn], [WeighedByAccountId],
     [WeighingAgreedAt], [WeighingAgreedByAccountId], [WeighingAgreedKg], [WeighingAgreedFor], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
SELECT NEWID(), l.[Id], 1, l.[LotCode] + N'-P1', TRY_CONVERT(uniqueidentifier, po.[OrderIdText]), l.[WeighedKg], l.[WeighedAt], l.[WeighedOn], l.[WeighedByAccountId],
       l.[WeighingAgreedAt], l.[WeighingAgreedByAccountId], l.[WeighingAgreedKg], l.[WeighingAgreedFor], l.[CreatedAt], l.[CreatedBy], NULL, NULL
FROM [HarvestLots] l
LEFT JOIN [HarvestPlanLines] pl ON pl.[Id] = l.[HarvestPlanLineId]
LEFT JOIN (
    SELECT hp.[PlanId], MIN(CONVERT(nvarchar(36), hp.[OrderId])) AS [OrderIdText]
    FROM [SalesOrderHarvestPlans] hp
    INNER JOIN [SalesOrders] o ON o.[Id] = hp.[OrderId] AND o.[StatusId] <> 4404
    GROUP BY hp.[PlanId]
    HAVING COUNT(*) = 1
) po ON po.[PlanId] = pl.[PlanId]");

            migrationBuilder.Sql("UPDATE c SET c.[SheetId] = s.[Id] FROM [HarvestLotCages] c INNER JOIN [HarvestLotWeighingSheets] s ON s.[LotId] = c.[LotId]");
            migrationBuilder.Sql("UPDATE c SET c.[SheetId] = s.[Id] FROM [HarvestLotTraderCages] c INNER JOIN [HarvestLotWeighingSheets] s ON s.[LotId] = c.[LotId]");
            migrationBuilder.Sql("UPDATE c SET c.[SheetId] = s.[Id] FROM [HarvestLotCageDisputes] c INNER JOIN [HarvestLotWeighingSheets] s ON s.[LotId] = c.[LotId]");

            // An invoice line points to the sheet of its lot when the invoice is for the sheet's order, so the kg already sold are not held for that order again.
            migrationBuilder.Sql(@"
UPDATE il SET il.[WeighingSheetId] = s.[Id]
FROM [SalesInvoiceLines] il
INNER JOIN [SalesInvoices] i ON i.[Id] = il.[InvoiceId]
INNER JOIN [HarvestLotWeighingSheets] s ON s.[LotId] = il.[HarvestLotId] AND s.[SalesOrderId] = i.[SalesOrderId]");

            migrationBuilder.DropForeignKey(
                name: "FK_HarvestLots_Accounts_WeighingAgreedByAccountId",
                table: "HarvestLots");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotTraderCages_LotId_Number",
                table: "HarvestLotTraderCages");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLots_WeighingAgreedByAccountId",
                table: "HarvestLots");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCages_LotId_Number",
                table: "HarvestLotCages");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCageDisputes_LotId_Round_CageNumber",
                table: "HarvestLotCageDisputes");

            migrationBuilder.DropColumn(
                name: "WeighingAgreedAt",
                table: "HarvestLots");

            migrationBuilder.DropColumn(
                name: "WeighingAgreedByAccountId",
                table: "HarvestLots");

            migrationBuilder.DropColumn(
                name: "WeighingAgreedFor",
                table: "HarvestLots");

            migrationBuilder.DropColumn(
                name: "WeighingAgreedKg",
                table: "HarvestLots");

            migrationBuilder.AlterColumn<Guid>(name: "SheetId", table: "HarvestLotTraderCages", type: "uniqueidentifier", nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "SheetId", table: "HarvestLotCages", type: "uniqueidentifier", nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "SheetId", table: "HarvestLotCageDisputes", type: "uniqueidentifier", nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceLines_WeighingSheetId",
                table: "SalesInvoiceLines",
                column: "WeighingSheetId");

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
                name: "IX_HarvestLotCages_LotId",
                table: "HarvestLotCages",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCages_SheetId_Number",
                table: "HarvestLotCages",
                columns: new[] { "SheetId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCageDisputes_LotId",
                table: "HarvestLotCageDisputes",
                column: "LotId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCageDisputes_SheetId_Round_CageNumber",
                table: "HarvestLotCageDisputes",
                columns: new[] { "SheetId", "Round", "CageNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotWeighingSheets_Code",
                table: "HarvestLotWeighingSheets",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotWeighingSheets_LotId_Number",
                table: "HarvestLotWeighingSheets",
                columns: new[] { "LotId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotWeighingSheets_SalesOrderId",
                table: "HarvestLotWeighingSheets",
                column: "SalesOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotWeighingSheets_WeighedByAccountId",
                table: "HarvestLotWeighingSheets",
                column: "WeighedByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotWeighingSheets_WeighingAgreedByAccountId",
                table: "HarvestLotWeighingSheets",
                column: "WeighingAgreedByAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestLotCageDisputes_HarvestLotWeighingSheets_SheetId",
                table: "HarvestLotCageDisputes",
                column: "SheetId",
                principalTable: "HarvestLotWeighingSheets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestLotCages_HarvestLotWeighingSheets_SheetId",
                table: "HarvestLotCages",
                column: "SheetId",
                principalTable: "HarvestLotWeighingSheets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestLotTraderCages_HarvestLotWeighingSheets_SheetId",
                table: "HarvestLotTraderCages",
                column: "SheetId",
                principalTable: "HarvestLotWeighingSheets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesInvoiceLines_HarvestLotWeighingSheets_WeighingSheetId",
                table: "SalesInvoiceLines",
                column: "WeighingSheetId",
                principalTable: "HarvestLotWeighingSheets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_HarvestLotCageDisputes_HarvestLotWeighingSheets_SheetId",
                table: "HarvestLotCageDisputes");

            migrationBuilder.DropForeignKey(
                name: "FK_HarvestLotCages_HarvestLotWeighingSheets_SheetId",
                table: "HarvestLotCages");

            migrationBuilder.DropForeignKey(
                name: "FK_HarvestLotTraderCages_HarvestLotWeighingSheets_SheetId",
                table: "HarvestLotTraderCages");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoiceLines_HarvestLotWeighingSheets_WeighingSheetId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropTable(
                name: "HarvestLotWeighingSheets");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoiceLines_WeighingSheetId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotTraderCages_LotId",
                table: "HarvestLotTraderCages");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotTraderCages_SheetId_Number",
                table: "HarvestLotTraderCages");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCages_LotId",
                table: "HarvestLotCages");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCages_SheetId_Number",
                table: "HarvestLotCages");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCageDisputes_LotId",
                table: "HarvestLotCageDisputes");

            migrationBuilder.DropIndex(
                name: "IX_HarvestLotCageDisputes_SheetId_Round_CageNumber",
                table: "HarvestLotCageDisputes");

            migrationBuilder.DropColumn(
                name: "WeighingSheetId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "SheetId",
                table: "HarvestLotTraderCages");

            migrationBuilder.DropColumn(
                name: "SheetId",
                table: "HarvestLotCages");

            migrationBuilder.DropColumn(
                name: "SheetId",
                table: "HarvestLotCageDisputes");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WeighingAgreedAt",
                table: "HarvestLots",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WeighingAgreedByAccountId",
                table: "HarvestLots",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "WeighingAgreedFor",
                table: "HarvestLots",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "WeighingAgreedKg",
                table: "HarvestLots",
                type: "decimal(18,3)",
                precision: 18,
                scale: 3,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotTraderCages_LotId_Number",
                table: "HarvestLotTraderCages",
                columns: new[] { "LotId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLots_WeighingAgreedByAccountId",
                table: "HarvestLots",
                column: "WeighingAgreedByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCages_LotId_Number",
                table: "HarvestLotCages",
                columns: new[] { "LotId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotCageDisputes_LotId_Round_CageNumber",
                table: "HarvestLotCageDisputes",
                columns: new[] { "LotId", "Round", "CageNumber" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_HarvestLots_Accounts_WeighingAgreedByAccountId",
                table: "HarvestLots",
                column: "WeighingAgreedByAccountId",
                principalTable: "Accounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
