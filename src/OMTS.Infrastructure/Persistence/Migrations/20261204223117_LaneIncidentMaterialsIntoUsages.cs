using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Drops LaneIncidentMaterials, a copy of the item, quantity and issue of one MaterialUsages row per repair material: the usage row now names the
    /// repair in LaneIncidentId, so the lane history reads the usage itself and can no longer show other figures. Hand-written: the scaffold dropped the
    /// table before copying the link. Down rebuilds the copy from the usage rows (new Ids: nothing references them).
    /// </summary>
    public partial class LaneIncidentMaterialsIntoUsages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "LaneIncidentId",
                table: "MaterialUsages",
                type: "uniqueidentifier",
                nullable: true);

            // One usage row belongs to one repair: stop rather than keep only one of two links.
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM LaneIncidentMaterials WITH (TABLOCKX, HOLDLOCK) GROUP BY MaterialUsageId HAVING COUNT(DISTINCT IncidentId) > 1)
                    THROW 50001, 'A material usage is linked to two lane incidents; fix LaneIncidentMaterials before this migration.', 1;

                UPDATE u SET LaneIncidentId = m.IncidentId
                FROM MaterialUsages u WITH (TABLOCKX, HOLDLOCK)
                JOIN LaneIncidentMaterials m ON m.MaterialUsageId = u.Id;
                """);

            migrationBuilder.DropTable(
                name: "LaneIncidentMaterials");

            migrationBuilder.CreateIndex(
                name: "IX_MaterialUsages_LaneIncidentId",
                table: "MaterialUsages",
                column: "LaneIncidentId");

            migrationBuilder.AddForeignKey(
                name: "FK_MaterialUsages_LaneIncidents_LaneIncidentId",
                table: "MaterialUsages",
                column: "LaneIncidentId",
                principalTable: "LaneIncidents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "LaneIncidentMaterials",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IssueId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaterialUsageId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Quantity = table.Column<decimal>(type: "decimal(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LaneIncidentMaterials", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LaneIncidentMaterials_FarmingInputItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "FarmingInputItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LaneIncidentMaterials_InputIssues_IssueId",
                        column: x => x.IssueId,
                        principalTable: "InputIssues",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LaneIncidentMaterials_LaneIncidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "LaneIncidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_LaneIncidentMaterials_MaterialUsages_MaterialUsageId",
                        column: x => x.MaterialUsageId,
                        principalTable: "MaterialUsages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.Sql("""
                INSERT INTO LaneIncidentMaterials (Id, IncidentId, IssueId, ItemId, MaterialUsageId, Quantity)
                SELECT NEWID(), u.LaneIncidentId, u.IssueId, u.ItemId, u.Id, u.Quantity
                FROM MaterialUsages u WITH (TABLOCKX, HOLDLOCK)
                WHERE u.LaneIncidentId IS NOT NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_LaneIncidentMaterials_IncidentId",
                table: "LaneIncidentMaterials",
                column: "IncidentId");

            migrationBuilder.CreateIndex(
                name: "IX_LaneIncidentMaterials_IssueId",
                table: "LaneIncidentMaterials",
                column: "IssueId");

            migrationBuilder.CreateIndex(
                name: "IX_LaneIncidentMaterials_ItemId",
                table: "LaneIncidentMaterials",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_LaneIncidentMaterials_MaterialUsageId",
                table: "LaneIncidentMaterials",
                column: "MaterialUsageId");

            migrationBuilder.DropForeignKey(
                name: "FK_MaterialUsages_LaneIncidents_LaneIncidentId",
                table: "MaterialUsages");

            migrationBuilder.DropIndex(
                name: "IX_MaterialUsages_LaneIncidentId",
                table: "MaterialUsages");

            migrationBuilder.DropColumn(
                name: "LaneIncidentId",
                table: "MaterialUsages");
        }
    }
}
