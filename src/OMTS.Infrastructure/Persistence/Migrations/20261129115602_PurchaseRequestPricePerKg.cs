using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PurchaseRequestPricePerKg : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Prices",
                table: "PurchaseRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests");

            // Owner decisions of 29/11/2026: the price is per kg of oysters. The columns are renamed, not dropped, and a price a request already has is turned into
            // one per kg with the estimated kg of a cage of its product, as the app works it out: the factor of its Lồng unit, else the average kg of a cage of the cooperative.
            migrationBuilder.RenameColumn(
                name: "PricePerCage",
                table: "PurchaseRequests",
                newName: "PricePerKg");

            migrationBuilder.RenameColumn(
                name: "ProposedPricePerCage",
                table: "PurchaseRequests",
                newName: "ProposedPricePerKg");

            migrationBuilder.Sql(ConvertSql("/"));

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Prices",
                table: "PurchaseRequests",
                sql: "([PricePerKg] IS NULL OR [PricePerKg] > 0) AND ([ProposedPricePerKg] IS NULL OR [ProposedPricePerKg] > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests",
                sql: "([ProposedAt] IS NULL AND [ProposedCages] IS NULL AND [ProposedPricePerKg] IS NULL AND [ProposedByAccountId] IS NULL AND [ProposalAgreedAt] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ProposedCages] IS NOT NULL AND [ProposedCages] > 0 AND [ProposedCages] <= [RequestedCages] AND [ProposedPricePerKg] IS NOT NULL AND [ProposedByAccountId] IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Prices",
                table: "PurchaseRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests");

            migrationBuilder.Sql(ConvertSql("*"));

            migrationBuilder.RenameColumn(
                name: "PricePerKg",
                table: "PurchaseRequests",
                newName: "PricePerCage");

            migrationBuilder.RenameColumn(
                name: "ProposedPricePerKg",
                table: "PurchaseRequests",
                newName: "ProposedPricePerCage");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Prices",
                table: "PurchaseRequests",
                sql: "([PricePerCage] IS NULL OR [PricePerCage] > 0) AND ([ProposedPricePerCage] IS NULL OR [ProposedPricePerCage] > 0)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PurchaseRequest_Proposal",
                table: "PurchaseRequests",
                sql: "([ProposedAt] IS NULL AND [ProposedCages] IS NULL AND [ProposedPricePerCage] IS NULL AND [ProposedByAccountId] IS NULL AND [ProposalAgreedAt] IS NULL) OR ([ProposedAt] IS NOT NULL AND [ProposedCages] IS NOT NULL AND [ProposedCages] > 0 AND [ProposedCages] <= [RequestedCages] AND [ProposedPricePerCage] IS NOT NULL AND [ProposedByAccountId] IS NOT NULL)");
        }

        // Divides ("/") the prices by the kg of a cage, or multiplies ("*") them back, to whole VND and never below 1 (the prices stay above 0).
        private static string ConvertSql(string op) => $"""
            UPDATE r SET
                r.PricePerKg = CASE WHEN r.PricePerKg IS NULL THEN NULL WHEN ROUND(r.PricePerKg {op} k.KgPerCage, 0) < 1 THEN 1 ELSE ROUND(r.PricePerKg {op} k.KgPerCage, 0) END,
                r.ProposedPricePerKg = CASE WHEN r.ProposedPricePerKg IS NULL THEN NULL WHEN ROUND(r.ProposedPricePerKg {op} k.KgPerCage, 0) < 1 THEN 1 ELSE ROUND(r.ProposedPricePerKg {op} k.KgPerCage, 0) END
            FROM [PurchaseRequests] r
            CROSS APPLY (SELECT COALESCE(
                (SELECT TOP 1 pu.[Factor] FROM [ProductUnits] pu JOIN [InputUnits] u ON u.[Id] = pu.[UnitId]
                    WHERE pu.[ProductId] = r.[ProductId] AND pu.[IsBase] = 0 AND LTRIM(RTRIM(u.[Name])) COLLATE Latin1_General_CI_AI = N'long'),
                (SELECT TOP 1 c.[AverageKgPerCage] FROM [Cooperatives] c)) AS KgPerCage) k
            WHERE (r.PricePerKg IS NOT NULL OR r.ProposedPricePerKg IS NOT NULL) AND k.KgPerCage > 0;
            """;
    }
}
