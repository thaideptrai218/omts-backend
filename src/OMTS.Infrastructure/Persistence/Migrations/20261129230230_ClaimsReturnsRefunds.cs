using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClaimsReturnsRefunds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims");

            migrationBuilder.AddColumn<decimal>(
                name: "DebtPart",
                table: "SalesReturns",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "QualityClaimId",
                table: "SalesReturns",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "RefundPart",
                table: "SalesReturns",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<Guid>(
                name: "PriceAdjustmentId",
                table: "SalesInvoicePriceCuts",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SalesPriceAdjustmentId",
                table: "CustomerPayments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SalesReturnId",
                table: "CustomerPayments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SalesPriceAdjustments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AdjustmentDate = table.Column<DateOnly>(type: "date", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    DebtPart = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    RefundPart = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: false),
                    RecordedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CancelledAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CancelledByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CancelReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalesPriceAdjustments", x => x.Id);
                    table.CheckConstraint("CK_SalesPriceAdjustment_Amount", "[Amount] > 0");
                    table.CheckConstraint("CK_SalesPriceAdjustment_Cancelled_Has_Reason", "[CancelledAt] IS NULL OR ([CancelReason] IS NOT NULL AND [CancelledByAccountId] IS NOT NULL)");
                    table.CheckConstraint("CK_SalesPriceAdjustment_Parts_Make_Amount", "[DebtPart] >= 0 AND [RefundPart] >= 0 AND [DebtPart] + [RefundPart] = [Amount]");
                    table.ForeignKey(
                        name: "FK_SalesPriceAdjustments_Accounts_CancelledByAccountId",
                        column: x => x.CancelledByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesPriceAdjustments_Accounts_RecordedByAccountId",
                        column: x => x.RecordedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesPriceAdjustments_Customers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "Customers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesPriceAdjustments_QualityClaims_ClaimId",
                        column: x => x.ClaimId,
                        principalTable: "QualityClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_SalesPriceAdjustments_SalesInvoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalTable: "SalesInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "Statuses",
                keyColumn: "Id",
                keyValue: 3703,
                column: "IsFinal",
                value: false);

            migrationBuilder.InsertData(
                table: "Statuses",
                columns: new[] { "Id", "Code", "DisplayName", "Group", "IsFinal", "SortOrder" },
                values: new object[] { 3706, "RESOLVED", "Resolved", "QUALITY_CLAIM", false, 6 });

            migrationBuilder.CreateIndex(
                name: "IX_SalesReturns_QualityClaimId",
                table: "SalesReturns",
                column: "QualityClaimId");

            // A return recorded before refunds existed took its whole value off the customer debt.
            migrationBuilder.Sql("UPDATE [SalesReturns] SET [DebtPart] = [Value]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesReturn_Parts_Make_Value",
                table: "SalesReturns",
                sql: "[DebtPart] >= 0 AND [RefundPart] >= 0 AND [DebtPart] + [RefundPart] = [Value]");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoicePriceCuts_PriceAdjustmentId",
                table: "SalesInvoicePriceCuts",
                column: "PriceAdjustmentId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3703, 3705, 3706) OR [AnsweredAt] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3704, 3703, 3705, 3706) OR [Offer] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_SalesPriceAdjustmentId",
                table: "CustomerPayments",
                column: "SalesPriceAdjustmentId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerPayments_SalesReturnId",
                table: "CustomerPayments",
                column: "SalesReturnId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesPriceAdjustments_AdjustmentDate",
                table: "SalesPriceAdjustments",
                column: "AdjustmentDate");

            migrationBuilder.CreateIndex(
                name: "IX_SalesPriceAdjustments_CancelledByAccountId",
                table: "SalesPriceAdjustments",
                column: "CancelledByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesPriceAdjustments_Code",
                table: "SalesPriceAdjustments",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SalesPriceAdjustments_CustomerId",
                table: "SalesPriceAdjustments",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesPriceAdjustments_InvoiceId",
                table: "SalesPriceAdjustments",
                column: "InvoiceId");

            migrationBuilder.CreateIndex(
                name: "IX_SalesPriceAdjustments_RecordedByAccountId",
                table: "SalesPriceAdjustments",
                column: "RecordedByAccountId");

            migrationBuilder.CreateIndex(
                name: "UX_SalesPriceAdjustments_Claim_Standing",
                table: "SalesPriceAdjustments",
                column: "ClaimId",
                unique: true,
                filter: "[CancelledAt] IS NULL");

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerPayments_SalesPriceAdjustments_SalesPriceAdjustmentId",
                table: "CustomerPayments",
                column: "SalesPriceAdjustmentId",
                principalTable: "SalesPriceAdjustments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CustomerPayments_SalesReturns_SalesReturnId",
                table: "CustomerPayments",
                column: "SalesReturnId",
                principalTable: "SalesReturns",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesInvoicePriceCuts_SalesPriceAdjustments_PriceAdjustmentId",
                table: "SalesInvoicePriceCuts",
                column: "PriceAdjustmentId",
                principalTable: "SalesPriceAdjustments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesReturns_QualityClaims_QualityClaimId",
                table: "SalesReturns",
                column: "QualityClaimId",
                principalTable: "QualityClaims",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CustomerPayments_SalesPriceAdjustments_SalesPriceAdjustmentId",
                table: "CustomerPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_CustomerPayments_SalesReturns_SalesReturnId",
                table: "CustomerPayments");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoicePriceCuts_SalesPriceAdjustments_PriceAdjustmentId",
                table: "SalesInvoicePriceCuts");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesReturns_QualityClaims_QualityClaimId",
                table: "SalesReturns");

            migrationBuilder.DropTable(
                name: "SalesPriceAdjustments");

            migrationBuilder.DropIndex(
                name: "IX_SalesReturns_QualityClaimId",
                table: "SalesReturns");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesReturn_Parts_Make_Value",
                table: "SalesReturns");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoicePriceCuts_PriceAdjustmentId",
                table: "SalesInvoicePriceCuts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_SalesPriceAdjustmentId",
                table: "CustomerPayments");

            migrationBuilder.DropIndex(
                name: "IX_CustomerPayments_SalesReturnId",
                table: "CustomerPayments");

            migrationBuilder.DeleteData(
                table: "Statuses",
                keyColumn: "Id",
                keyValue: 3706);

            migrationBuilder.DropColumn(
                name: "DebtPart",
                table: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "QualityClaimId",
                table: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "RefundPart",
                table: "SalesReturns");

            migrationBuilder.DropColumn(
                name: "PriceAdjustmentId",
                table: "SalesInvoicePriceCuts");

            migrationBuilder.DropColumn(
                name: "SalesPriceAdjustmentId",
                table: "CustomerPayments");

            migrationBuilder.DropColumn(
                name: "SalesReturnId",
                table: "CustomerPayments");

            migrationBuilder.UpdateData(
                table: "Statuses",
                keyColumn: "Id",
                keyValue: 3703,
                column: "IsFinal",
                value: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3703, 3705) OR [AnsweredAt] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3704, 3703, 3705) OR [Offer] IS NOT NULL");
        }
    }
}
