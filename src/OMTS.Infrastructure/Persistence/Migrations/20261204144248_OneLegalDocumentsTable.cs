using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The certifications of the cooperative and the licenses of the zones share one table, LegalDocuments. Written by hand: the zone licenses table is renamed in place and the certifications are copied into it, both keeping their ids; the scaffolded version dropped the certifications.
    /// </summary>
    public partial class OneLegalDocumentsTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old API still serves while the migration runs: without the locks a paper saved between the copy and the drop is lost. Held until the migration commits.
            migrationBuilder.Sql(
                """
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [ZoneComplianceDocuments] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [CooperativeCertifications] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_ZoneComplianceDocuments_FarmingZones_ZoneId",
                table: "ZoneComplianceDocuments");

            migrationBuilder.DropForeignKey(
                name: "FK_ZoneComplianceDocuments_ZoneComplianceDocuments_ReplacesDocumentId",
                table: "ZoneComplianceDocuments");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ZoneComplianceDocuments",
                table: "ZoneComplianceDocuments");

            migrationBuilder.RenameTable(
                name: "ZoneComplianceDocuments",
                newName: "LegalDocuments");

            migrationBuilder.RenameColumn(
                name: "IssuingAuthority",
                table: "LegalDocuments",
                newName: "Issuer");

            migrationBuilder.RenameColumn(
                name: "EvidenceFileUrl",
                table: "LegalDocuments",
                newName: "FileUrl");

            migrationBuilder.RenameColumn(
                name: "DocumentNumber",
                table: "LegalDocuments",
                newName: "Number");

            migrationBuilder.RenameIndex(
                name: "IX_ZoneComplianceDocuments_ZoneId",
                table: "LegalDocuments",
                newName: "IX_LegalDocuments_ZoneId");

            migrationBuilder.RenameIndex(
                name: "IX_ZoneComplianceDocuments_ReplacesDocumentId",
                table: "LegalDocuments",
                newName: "IX_LegalDocuments_ReplacesDocumentId");

            migrationBuilder.RenameIndex(
                name: "IX_ZoneComplianceDocuments_ExpiryDate",
                table: "LegalDocuments",
                newName: "IX_LegalDocuments_ExpiryDate");

            migrationBuilder.AlterColumn<Guid>(
                name: "ZoneId",
                table: "LegalDocuments",
                type: "uniqueidentifier",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier");

            migrationBuilder.AlterColumn<string>(
                name: "Number",
                table: "LegalDocuments",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100);

            migrationBuilder.AddColumn<Guid>(
                name: "CooperativeId",
                table: "LegalDocuments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "LegalDocuments",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            // Added empty, filled, then made required: a default value would stay on the column.
            migrationBuilder.AddColumn<string>(
                name: "OwnerType",
                table: "LegalDocuments",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.Sql("UPDATE [LegalDocuments] SET [OwnerType] = N'Zone';");

            migrationBuilder.AlterColumn<string>(
                name: "OwnerType",
                table: "LegalDocuments",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(20)",
                oldMaxLength: 20,
                oldNullable: true);

            // The certifications keep their ids: their endpoints, audit rows and files refer to them.
            migrationBuilder.Sql(
                """
                INSERT INTO [LegalDocuments] ([Id], [OwnerType], [CooperativeId], [Name], [Number], [Issuer], [ExpiryDate], [FileUrl], [ExpiringReminderSentAt], [ExpiredReminderSentAt], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], N'Cooperative', [CooperativeId], [Name], [Number], [Issuer], [ExpiryDate], [FileUrl], [ExpiringReminderSentAt], [ExpiredReminderSentAt], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [CooperativeCertifications];
                """);

            migrationBuilder.DropTable(
                name: "CooperativeCertifications");

            migrationBuilder.AddPrimaryKey(
                name: "PK_LegalDocuments",
                table: "LegalDocuments",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_LegalDocuments_CooperativeId",
                table: "LegalDocuments",
                column: "CooperativeId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_LegalDocuments_Owner",
                table: "LegalDocuments",
                sql: "([OwnerType] = N'Cooperative' AND [CooperativeId] IS NOT NULL AND [ZoneId] IS NULL AND [Name] IS NOT NULL AND [DocumentType] IS NULL AND [Holder] IS NULL AND [LegalScope] IS NULL AND [EffectiveDate] IS NULL AND [ReplacesDocumentId] IS NULL) OR ([OwnerType] = N'Zone' AND [ZoneId] IS NOT NULL AND [CooperativeId] IS NULL AND [Name] IS NULL AND [Number] IS NOT NULL)");

            migrationBuilder.AddForeignKey(
                name: "FK_LegalDocuments_Cooperatives_CooperativeId",
                table: "LegalDocuments",
                column: "CooperativeId",
                principalTable: "Cooperatives",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegalDocuments_FarmingZones_ZoneId",
                table: "LegalDocuments",
                column: "ZoneId",
                principalTable: "FarmingZones",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_LegalDocuments_LegalDocuments_ReplacesDocumentId",
                table: "LegalDocuments",
                column: "ReplacesDocumentId",
                principalTable: "LegalDocuments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [LegalDocuments] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.CreateTable(
                name: "CooperativeCertifications",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CooperativeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ExpiredReminderSentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ExpiringReminderSentAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ExpiryDate = table.Column<DateOnly>(type: "date", nullable: true),
                    FileUrl = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Issuer = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Number = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CooperativeCertifications", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CooperativeCertifications_Cooperatives_CooperativeId",
                        column: x => x.CooperativeId,
                        principalTable: "Cooperatives",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CooperativeCertifications_CooperativeId",
                table: "CooperativeCertifications",
                column: "CooperativeId");

            // The certifications go back to their own table with their ids; the zone licenses stay and the table takes its old name.
            migrationBuilder.Sql(
                """
                INSERT INTO [CooperativeCertifications] ([Id], [CooperativeId], [Name], [Number], [Issuer], [ExpiryDate], [FileUrl], [ExpiringReminderSentAt], [ExpiredReminderSentAt], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [CooperativeId], [Name], [Number], [Issuer], [ExpiryDate], [FileUrl], [ExpiringReminderSentAt], [ExpiredReminderSentAt], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [LegalDocuments] WHERE [OwnerType] = N'Cooperative';
                DELETE FROM [LegalDocuments] WHERE [OwnerType] = N'Cooperative';
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_LegalDocuments_Cooperatives_CooperativeId",
                table: "LegalDocuments");

            migrationBuilder.DropForeignKey(
                name: "FK_LegalDocuments_FarmingZones_ZoneId",
                table: "LegalDocuments");

            migrationBuilder.DropForeignKey(
                name: "FK_LegalDocuments_LegalDocuments_ReplacesDocumentId",
                table: "LegalDocuments");

            migrationBuilder.DropPrimaryKey(
                name: "PK_LegalDocuments",
                table: "LegalDocuments");

            migrationBuilder.DropIndex(
                name: "IX_LegalDocuments_CooperativeId",
                table: "LegalDocuments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_LegalDocuments_Owner",
                table: "LegalDocuments");

            migrationBuilder.DropColumn(
                name: "CooperativeId",
                table: "LegalDocuments");

            migrationBuilder.DropColumn(
                name: "Name",
                table: "LegalDocuments");

            migrationBuilder.DropColumn(
                name: "OwnerType",
                table: "LegalDocuments");

            migrationBuilder.RenameTable(
                name: "LegalDocuments",
                newName: "ZoneComplianceDocuments");

            migrationBuilder.RenameColumn(
                name: "Number",
                table: "ZoneComplianceDocuments",
                newName: "DocumentNumber");

            migrationBuilder.RenameColumn(
                name: "Issuer",
                table: "ZoneComplianceDocuments",
                newName: "IssuingAuthority");

            migrationBuilder.RenameColumn(
                name: "FileUrl",
                table: "ZoneComplianceDocuments",
                newName: "EvidenceFileUrl");

            migrationBuilder.RenameIndex(
                name: "IX_LegalDocuments_ZoneId",
                table: "ZoneComplianceDocuments",
                newName: "IX_ZoneComplianceDocuments_ZoneId");

            migrationBuilder.RenameIndex(
                name: "IX_LegalDocuments_ReplacesDocumentId",
                table: "ZoneComplianceDocuments",
                newName: "IX_ZoneComplianceDocuments_ReplacesDocumentId");

            migrationBuilder.RenameIndex(
                name: "IX_LegalDocuments_ExpiryDate",
                table: "ZoneComplianceDocuments",
                newName: "IX_ZoneComplianceDocuments_ExpiryDate");

            // Every row left is a zone license, so both columns are filled (the check constraint required it).
            migrationBuilder.AlterColumn<Guid>(
                name: "ZoneId",
                table: "ZoneComplianceDocuments",
                type: "uniqueidentifier",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uniqueidentifier",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "DocumentNumber",
                table: "ZoneComplianceDocuments",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100,
                oldNullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_ZoneComplianceDocuments",
                table: "ZoneComplianceDocuments",
                column: "Id");

            migrationBuilder.AddForeignKey(
                name: "FK_ZoneComplianceDocuments_FarmingZones_ZoneId",
                table: "ZoneComplianceDocuments",
                column: "ZoneId",
                principalTable: "FarmingZones",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ZoneComplianceDocuments_ZoneComplianceDocuments_ReplacesDocumentId",
                table: "ZoneComplianceDocuments",
                column: "ReplacesDocumentId",
                principalTable: "ZoneComplianceDocuments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
