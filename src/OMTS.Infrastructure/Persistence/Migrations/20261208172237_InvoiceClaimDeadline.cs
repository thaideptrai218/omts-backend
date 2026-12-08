using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InvoiceClaimDeadline : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateOnly>(
                name: "ClaimDeadline",
                table: "SalesInvoices",
                type: "date",
                nullable: true);

            // An invoice made before this column gets the days its cooperative has set now, which is what applied to it until here.
            migrationBuilder.Sql(
                "UPDATE i SET ClaimDeadline = DATEADD(day, c.ClaimWindowDays, i.InvoiceDate) " +
                "FROM SalesInvoices i JOIN FarmingZones z ON z.Id = i.ZoneId JOIN Cooperatives c ON c.Id = z.CooperativeId;");

            migrationBuilder.AlterColumn<DateOnly>(
                name: "ClaimDeadline",
                table: "SalesInvoices",
                type: "date",
                nullable: false,
                oldClrType: typeof(DateOnly),
                oldType: "date",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ClaimDeadline",
                table: "SalesInvoices");
        }
    }
}
