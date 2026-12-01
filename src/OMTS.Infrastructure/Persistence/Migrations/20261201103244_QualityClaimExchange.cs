using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QualityClaimExchange : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_QualityClaims_Invoice_Awaiting",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims");

            migrationBuilder.CreateTable(
                name: "QualityClaimRounds",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    Step = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Offer = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(18,0)", precision: 18, scale: 0, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    At = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    AccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityClaimRounds", x => x.Id);
                    table.CheckConstraint("CK_QualityClaimRound_Amount", "[Amount] IS NULL OR [Amount] > 0");
                    table.CheckConstraint("CK_QualityClaimRound_SortOrder", "[SortOrder] >= 1");
                    table.ForeignKey(
                        name: "FK_QualityClaimRounds_Accounts_AccountId",
                        column: x => x.AccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QualityClaimRounds_QualityClaims_ClaimId",
                        column: x => x.ClaimId,
                        principalTable: "QualityClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "Statuses",
                columns: new[] { "Id", "Code", "DisplayName", "Group", "IsFinal", "SortOrder" },
                values: new object[] { 3707, "PRICE_CUT_REQUESTED", "Price cut requested", "QUALITY_CLAIM", false, 7 });

            migrationBuilder.CreateIndex(
                name: "UX_QualityClaims_Invoice_Awaiting",
                table: "QualityClaims",
                column: "InvoiceId",
                unique: true,
                filter: "[StatusId] IN (3701, 3704, 3707)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3703, 3705, 3706, 3707) OR [AnsweredAt] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3703, 3706, 3707) OR [Offer] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_PriceCutRequested_Has_Amount",
                table: "QualityClaims",
                sql: "[StatusId] <> 3707 OR [OfferAmount] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_QualityClaimRounds_AccountId",
                table: "QualityClaimRounds",
                column: "AccountId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityClaimRounds_ClaimId_SortOrder",
                table: "QualityClaimRounds",
                columns: new[] { "ClaimId", "SortOrder" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QualityClaimRounds");

            migrationBuilder.DropIndex(
                name: "UX_QualityClaims_Invoice_Awaiting",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims");

            migrationBuilder.DropCheckConstraint(
                name: "CK_QualityClaim_PriceCutRequested_Has_Amount",
                table: "QualityClaims");

            migrationBuilder.DeleteData(
                table: "Statuses",
                keyColumn: "Id",
                keyValue: 3707);

            migrationBuilder.CreateIndex(
                name: "UX_QualityClaims_Invoice_Awaiting",
                table: "QualityClaims",
                column: "InvoiceId",
                unique: true,
                filter: "[StatusId] IN (3701, 3704)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Answered_By_Trader",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3703, 3705, 3706) OR [AnsweredAt] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_QualityClaim_Offered_Has_Offer",
                table: "QualityClaims",
                sql: "[StatusId] NOT IN (3704, 3703, 3705, 3706) OR [Offer] IS NOT NULL");
        }
    }
}
