using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CooperativeClaimWindowDays : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ClaimWindowDays",
                table: "Cooperatives",
                type: "int",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Cooperative_ClaimWindowDays",
                table: "Cooperatives",
                sql: "[ClaimWindowDays] BETWEEN 1 AND 365");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Cooperative_ClaimWindowDays",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "ClaimWindowDays",
                table: "Cooperatives");
        }
    }
}
