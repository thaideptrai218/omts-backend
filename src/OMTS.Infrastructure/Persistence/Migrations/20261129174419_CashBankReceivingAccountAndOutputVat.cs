using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CashBankReceivingAccountAndOutputVat : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesOrder_Amounts",
                table: "SalesOrders");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesOrderLine_Amounts",
                table: "SalesOrderLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoice_Amounts",
                table: "SalesInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoice_Total",
                table: "SalesInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLine_Prices",
                table: "SalesInvoiceLines");

            migrationBuilder.RenameColumn(
                name: "BankAccount_AcceptedAt",
                table: "Cooperatives",
                newName: "ReceivingAcceptedAt");

            migrationBuilder.AddColumn<bool>(
                name: "IsSalesDefault",
                table: "VatRates",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<decimal>(
                name: "VatTotal",
                table: "SalesOrders",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatAmount",
                table: "SalesOrderLines",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatPercent",
                table: "SalesOrderLines",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VatRateId",
                table: "SalesOrderLines",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VatRateName",
                table: "SalesOrderLines",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "VatTotal",
                table: "SalesInvoices",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatAmount",
                table: "SalesInvoiceLines",
                type: "decimal(18,0)",
                precision: 18,
                scale: 0,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "VatPercent",
                table: "SalesInvoiceLines",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "VatRateId",
                table: "SalesInvoiceLines",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VatRateName",
                table: "SalesInvoiceLines",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "SalesVatRateId",
                table: "Products",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("7a1c4e20-0000-4b7a-8c10-000000000001"));

            migrationBuilder.AddColumn<Guid>(
                name: "ReceivingCashAccountId",
                table: "Cooperatives",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "VatRates",
                keyColumn: "Id",
                keyValue: new Guid("7a1c4e20-0000-4b7a-8c10-000000000001"),
                column: "IsSalesDefault",
                value: true);

            migrationBuilder.UpdateData(
                table: "VatRates",
                keyColumn: "Id",
                keyValue: new Guid("7a1c4e20-0000-4b7a-8c10-000000000002"),
                column: "IsSalesDefault",
                value: false);

            migrationBuilder.UpdateData(
                table: "VatRates",
                keyColumn: "Id",
                keyValue: new Guid("7a1c4e20-0000-4b7a-8c10-000000000003"),
                column: "IsSalesDefault",
                value: false);

            migrationBuilder.UpdateData(
                table: "VatRates",
                keyColumn: "Id",
                keyValue: new Guid("7a1c4e20-0000-4b7a-8c10-000000000004"),
                column: "IsSalesDefault",
                value: false);

            migrationBuilder.UpdateData(
                table: "VatRates",
                keyColumn: "Id",
                keyValue: new Guid("7a1c4e20-0000-4b7a-8c10-000000000005"),
                column: "IsSalesDefault",
                value: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesOrder_Amounts",
                table: "SalesOrders",
                sql: "[DiscountAmount] >= 0 AND [Subtotal] >= 0 AND [VatTotal] >= 0 AND [Total] >= 0 AND [DiscountAmount] <= [Subtotal] AND [Total] = [Subtotal] + [VatTotal] - [DiscountAmount]");

            migrationBuilder.CreateIndex(
                name: "IX_SalesOrderLines_VatRateId",
                table: "SalesOrderLines",
                column: "VatRateId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesOrderLine_Amounts",
                table: "SalesOrderLines",
                sql: "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Amount] >= 0 AND [VatAmount] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoice_Amounts",
                table: "SalesInvoices",
                sql: "[DiscountAmount] >= 0 AND [OtherCharges] >= 0 AND [Subtotal] >= 0 AND [VatTotal] >= 0 AND [PriceCutTotal] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoice_Total",
                table: "SalesInvoices",
                sql: "[Total] >= 0 AND [Total] = [Subtotal] + [VatTotal] - [DiscountAmount] + [OtherCharges] - [PriceCutTotal]");

            migrationBuilder.CreateIndex(
                name: "IX_SalesInvoiceLines_VatRateId",
                table: "SalesInvoiceLines",
                column: "VatRateId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLine_Prices",
                table: "SalesInvoiceLines",
                sql: "[UnitPrice] > 0 AND [ListPrice] > 0 AND [Amount] >= 0 AND [VatAmount] >= 0");

            migrationBuilder.CreateIndex(
                name: "IX_Products_SalesVatRateId",
                table: "Products",
                column: "SalesVatRateId");

            migrationBuilder.CreateIndex(
                name: "IX_Cooperatives_ReceivingCashAccountId",
                table: "Cooperatives",
                column: "ReceivingCashAccountId");

            migrationBuilder.AddForeignKey(
                name: "FK_Cooperatives_CashAccounts_ReceivingCashAccountId",
                table: "Cooperatives",
                column: "ReceivingCashAccountId",
                principalTable: "CashAccounts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_VatRates_SalesVatRateId",
                table: "Products",
                column: "SalesVatRateId",
                principalTable: "VatRates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesInvoiceLines_VatRates_VatRateId",
                table: "SalesInvoiceLines",
                column: "VatRateId",
                principalTable: "VatRates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SalesOrderLines_VatRates_VatRateId",
                table: "SalesOrderLines",
                column: "VatRateId",
                principalTable: "VatRates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Output VAT: every order and invoice line that exists was sold without VAT, so it takes the system rate KCT (VAT 0, its totals stay as they are). Every product starts on KCT (the column default above).
            migrationBuilder.Sql(
                """
                UPDATE SalesOrderLines SET VatRateId = '7A1C4E20-0000-4B7A-8C10-000000000001', VatRateName = N'KCT', VatPercent = NULL WHERE VatRateId IS NULL;
                UPDATE SalesInvoiceLines SET VatRateId = '7A1C4E20-0000-4B7A-8C10-000000000001', VatRateName = N'KCT', VatPercent = NULL WHERE VatRateId IS NULL;
                """);

            // The receiving bank account becomes a Bank account of the cash book that the cooperative points at. The active Bank account with the same bank and number is the one; one that was put out of use is put back in use,
            // since the VietQR codes pay into it. Where there is none, one is made (provider = the bank short name, holder = the accepted holder name). The accepted time stays on the cooperative.
            migrationBuilder.Sql(
                """
                UPDATE c SET ReceivingCashAccountId = m.Id
                FROM Cooperatives c
                CROSS APPLY (
                    SELECT TOP (1) a.Id FROM CashAccounts a
                    WHERE a.Kind = N'Bank' AND a.AccountNumber = c.BankAccount_AccountNumber
                      AND (a.BankBin = c.BankAccount_BankBin OR (a.BankBin IS NULL AND a.ProviderName = c.BankAccount_BankName))
                    ORDER BY a.IsActive DESC, a.CreatedAt) m
                WHERE c.BankAccount_BankBin IS NOT NULL AND c.BankAccount_AccountNumber IS NOT NULL;

                UPDATE a SET IsActive = 1, BankBin = c.BankAccount_BankBin, ProviderName = c.BankAccount_BankName, HolderName = c.BankAccount_AccountHolderName
                FROM CashAccounts a
                JOIN Cooperatives c ON c.ReceivingCashAccountId = a.Id
                WHERE c.BankAccount_BankBin IS NOT NULL;

                DECLARE @made TABLE (CooperativeId uniqueidentifier NOT NULL, AccountId uniqueidentifier NOT NULL);
                INSERT INTO @made (CooperativeId, AccountId)
                SELECT c.Id, NEWID() FROM Cooperatives c
                WHERE c.BankAccount_BankBin IS NOT NULL AND c.BankAccount_AccountNumber IS NOT NULL AND c.ReceivingCashAccountId IS NULL;

                INSERT INTO CashAccounts (Id, Kind, BankBin, ProviderName, AccountNumber, HolderName, IsActive, CreatedAt)
                SELECT m.AccountId, N'Bank', c.BankAccount_BankBin, c.BankAccount_BankName, c.BankAccount_AccountNumber, c.BankAccount_AccountHolderName, 1, SYSDATETIMEOFFSET()
                FROM @made m JOIN Cooperatives c ON c.Id = m.CooperativeId;

                UPDATE c SET ReceivingCashAccountId = m.AccountId
                FROM Cooperatives c JOIN @made m ON m.CooperativeId = c.Id;
                """);

            migrationBuilder.DropColumn(
                name: "BankAccount_AccountHolderName",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "BankAccount_AccountNumber",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "BankAccount_BankBin",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "BankAccount_BankName",
                table: "Cooperatives");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Cooperatives_CashAccounts_ReceivingCashAccountId",
                table: "Cooperatives");

            migrationBuilder.DropForeignKey(
                name: "FK_Products_VatRates_SalesVatRateId",
                table: "Products");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesInvoiceLines_VatRates_VatRateId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropForeignKey(
                name: "FK_SalesOrderLines_VatRates_VatRateId",
                table: "SalesOrderLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesOrder_Amounts",
                table: "SalesOrders");

            migrationBuilder.DropIndex(
                name: "IX_SalesOrderLines_VatRateId",
                table: "SalesOrderLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesOrderLine_Amounts",
                table: "SalesOrderLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoice_Amounts",
                table: "SalesInvoices");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoice_Total",
                table: "SalesInvoices");

            migrationBuilder.DropIndex(
                name: "IX_SalesInvoiceLines_VatRateId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropCheckConstraint(
                name: "CK_SalesInvoiceLine_Prices",
                table: "SalesInvoiceLines");

            migrationBuilder.DropIndex(
                name: "IX_Products_SalesVatRateId",
                table: "Products");

            migrationBuilder.DropIndex(
                name: "IX_Cooperatives_ReceivingCashAccountId",
                table: "Cooperatives");

            migrationBuilder.DropColumn(
                name: "IsSalesDefault",
                table: "VatRates");

            migrationBuilder.DropColumn(
                name: "VatTotal",
                table: "SalesOrders");

            migrationBuilder.DropColumn(
                name: "VatAmount",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "VatPercent",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "VatRateId",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "VatRateName",
                table: "SalesOrderLines");

            migrationBuilder.DropColumn(
                name: "VatTotal",
                table: "SalesInvoices");

            migrationBuilder.DropColumn(
                name: "VatAmount",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "VatPercent",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "VatRateId",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "VatRateName",
                table: "SalesInvoiceLines");

            migrationBuilder.DropColumn(
                name: "SalesVatRateId",
                table: "Products");

            migrationBuilder.RenameColumn(
                name: "ReceivingAcceptedAt",
                table: "Cooperatives",
                newName: "BankAccount_AcceptedAt");

            migrationBuilder.AddColumn<string>(
                name: "BankAccount_AccountHolderName",
                table: "Cooperatives",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankAccount_AccountNumber",
                table: "Cooperatives",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankAccount_BankBin",
                table: "Cooperatives",
                type: "nvarchar(6)",
                maxLength: 6,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankAccount_BankName",
                table: "Cooperatives",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            // Back to the copy on the cooperative: the details of the Bank account it points at.
            migrationBuilder.Sql(
                """
                UPDATE c SET BankAccount_BankBin = a.BankBin, BankAccount_BankName = a.ProviderName, BankAccount_AccountNumber = a.AccountNumber, BankAccount_AccountHolderName = a.HolderName
                FROM Cooperatives c JOIN CashAccounts a ON a.Id = c.ReceivingCashAccountId;
                """);

            migrationBuilder.DropColumn(
                name: "ReceivingCashAccountId",
                table: "Cooperatives");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesOrder_Amounts",
                table: "SalesOrders",
                sql: "[DiscountAmount] >= 0 AND [Subtotal] >= 0 AND [Total] >= 0 AND [DiscountAmount] <= [Subtotal] AND [Total] = [Subtotal] - [DiscountAmount]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesOrderLine_Amounts",
                table: "SalesOrderLines",
                sql: "[Quantity] > 0 AND [UnitPrice] >= 0 AND [Amount] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoice_Amounts",
                table: "SalesInvoices",
                sql: "[DiscountAmount] >= 0 AND [OtherCharges] >= 0 AND [Subtotal] >= 0 AND [PriceCutTotal] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoice_Total",
                table: "SalesInvoices",
                sql: "[Total] >= 0 AND [Total] = [Subtotal] - [DiscountAmount] + [OtherCharges] - [PriceCutTotal]");

            migrationBuilder.AddCheckConstraint(
                name: "CK_SalesInvoiceLine_Prices",
                table: "SalesInvoiceLines",
                sql: "[UnitPrice] > 0 AND [ListPrice] > 0 AND [Amount] >= 0");
        }
    }
}
