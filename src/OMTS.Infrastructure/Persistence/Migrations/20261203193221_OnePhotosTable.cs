using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OnePhotosTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old API still serves while the migration runs: without the locks a photo saved between the copy and the drop is lost, and one removed there comes back without its file. Held until the migration commits.
            migrationBuilder.Sql(
                """
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [RaftPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [LaneIncidentPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [NurseryBatchPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [SeedingRecordPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [CyclePlanPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [CultivationLogPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [HarvestLotPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [QualityClaimPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [InputItemPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [ProductPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [LandingPhotos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.CreateTable(
                name: "PhotoTypes",
                columns: table => new
                {
                    TypeId = table.Column<int>(type: "int", nullable: false),
                    TypeName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PhotoTypes", x => x.TypeId);
                });

            migrationBuilder.CreateTable(
                name: "Photos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TypeId = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Link = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    RaftId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LaneIncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NurseryBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    SeedingRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CultivationCycleId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CultivationLogId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    HarvestLotId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    QualityClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    InputItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Section = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Photos", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "PhotoTypes",
                columns: new[] { "TypeId", "TypeName" },
                values: new object[,]
                {
                    { 1, "Bè" },
                    { 2, "Sự cố làn" },
                    { 3, "Bắt đầu đợt ươm" },
                    { 4, "Hoàn tất đợt ươm" },
                    { 5, "Xuống giống" },
                    { 6, "Kế hoạch vụ nuôi" },
                    { 7, "Nhật ký canh tác" },
                    { 8, "Lô thu hoạch" },
                    { 9, "Khiếu nại chất lượng" },
                    { 10, "Vật tư" },
                    { 11, "Sản phẩm" },
                    { 12, "Trang giới thiệu" }
                });

            // The rows keep their ids: photo endpoints, audit rows and files refer to them. Three tables had no dates, so a claim photo takes the time the claim was sent and an item or product photo the time its owner was created; the pictures of the introduction page take the time of the migration.
            migrationBuilder.Sql(
                """
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [RaftId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], 1, [FileKey], [SortOrder], [RaftId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [RaftPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [LaneIncidentId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], 2, [FileKey], [SortOrder], [IncidentId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [LaneIncidentPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [NurseryBatchId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], CASE [Phase] WHEN N'Start' THEN 3 WHEN N'Completion' THEN 4 END, [FileKey], [SortOrder], [NurseryBatchId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [NurseryBatchPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [SeedingRecordId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], 5, [FileKey], [SortOrder], [SeedingRecordId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [SeedingRecordPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [CultivationCycleId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], 6, [FileKey], [SortOrder], [CycleId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [CyclePlanPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [CultivationLogId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], 7, [FileKey], [SortOrder], [LogId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [CultivationLogPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [HarvestLotId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], 8, [FileKey], [SortOrder], [LotId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [HarvestLotPhotos];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [QualityClaimId], [CreatedAt])
                SELECT p.[Id], 9, p.[FileKey], p.[SortOrder], p.[ClaimId], o.[SentAt] FROM [QualityClaimPhotos] p JOIN [QualityClaims] o ON o.[Id] = p.[ClaimId];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [InputItemId], [CreatedAt])
                SELECT p.[Id], 10, p.[StorageKey], p.[SortOrder], p.[ItemId], o.[CreatedAt] FROM [InputItemPhotos] p JOIN [FarmingInputItems] o ON o.[Id] = p.[ItemId];
                INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [ProductId], [CreatedAt])
                SELECT p.[Id], 11, p.[StorageKey], p.[SortOrder], p.[ProductId], o.[CreatedAt] FROM [ProductPhotos] p JOIN [Products] o ON o.[Id] = p.[ProductId];
                INSERT INTO [Photos] ([Id], [TypeId], [Name], [Link], [SortOrder], [Section], [CreatedAt])
                SELECT [Id], 12, [Caption], [StorageKey], [SortOrder], [Section], SYSDATETIMEOFFSET() FROM [LandingPhotos];
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Photos_CultivationCycleId_SortOrder",
                table: "Photos",
                columns: new[] { "CultivationCycleId", "SortOrder" },
                unique: true,
                filter: "[CultivationCycleId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_CultivationLogId_SortOrder",
                table: "Photos",
                columns: new[] { "CultivationLogId", "SortOrder" },
                unique: true,
                filter: "[CultivationLogId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_HarvestLotId_SortOrder",
                table: "Photos",
                columns: new[] { "HarvestLotId", "SortOrder" },
                unique: true,
                filter: "[HarvestLotId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_InputItemId",
                table: "Photos",
                column: "InputItemId");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_LaneIncidentId_SortOrder",
                table: "Photos",
                columns: new[] { "LaneIncidentId", "SortOrder" },
                unique: true,
                filter: "[LaneIncidentId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_NurseryBatchId_TypeId_SortOrder",
                table: "Photos",
                columns: new[] { "NurseryBatchId", "TypeId", "SortOrder" },
                unique: true,
                filter: "[NurseryBatchId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_ProductId",
                table: "Photos",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_QualityClaimId_SortOrder",
                table: "Photos",
                columns: new[] { "QualityClaimId", "SortOrder" },
                unique: true,
                filter: "[QualityClaimId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_RaftId_SortOrder",
                table: "Photos",
                columns: new[] { "RaftId", "SortOrder" },
                unique: true,
                filter: "[RaftId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_Section_SortOrder",
                table: "Photos",
                columns: new[] { "Section", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_Photos_SeedingRecordId_SortOrder",
                table: "Photos",
                columns: new[] { "SeedingRecordId", "SortOrder" },
                unique: true,
                filter: "[SeedingRecordId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Photos_TypeId",
                table: "Photos",
                column: "TypeId");

            migrationBuilder.CreateIndex(
                name: "IX_PhotoTypes_TypeName",
                table: "PhotoTypes",
                column: "TypeName",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Photos_Owner",
                table: "Photos",
                sql: "(([TypeId] IN (1) AND [RaftId] IS NOT NULL) OR ([TypeId] NOT IN (1) AND [RaftId] IS NULL)) AND (([TypeId] IN (2) AND [LaneIncidentId] IS NOT NULL) OR ([TypeId] NOT IN (2) AND [LaneIncidentId] IS NULL)) AND (([TypeId] IN (3, 4) AND [NurseryBatchId] IS NOT NULL) OR ([TypeId] NOT IN (3, 4) AND [NurseryBatchId] IS NULL)) AND (([TypeId] IN (5) AND [SeedingRecordId] IS NOT NULL) OR ([TypeId] NOT IN (5) AND [SeedingRecordId] IS NULL)) AND (([TypeId] IN (6) AND [CultivationCycleId] IS NOT NULL) OR ([TypeId] NOT IN (6) AND [CultivationCycleId] IS NULL)) AND (([TypeId] IN (7) AND [CultivationLogId] IS NOT NULL) OR ([TypeId] NOT IN (7) AND [CultivationLogId] IS NULL)) AND (([TypeId] IN (8) AND [HarvestLotId] IS NOT NULL) OR ([TypeId] NOT IN (8) AND [HarvestLotId] IS NULL)) AND (([TypeId] IN (9) AND [QualityClaimId] IS NOT NULL) OR ([TypeId] NOT IN (9) AND [QualityClaimId] IS NULL)) AND (([TypeId] IN (10) AND [InputItemId] IS NOT NULL) OR ([TypeId] NOT IN (10) AND [InputItemId] IS NULL)) AND (([TypeId] IN (11) AND [ProductId] IS NOT NULL) OR ([TypeId] NOT IN (11) AND [ProductId] IS NULL)) AND (([TypeId] IN (12) AND [Section] IS NOT NULL) OR ([TypeId] NOT IN (12) AND [Section] IS NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Photos_SortOrder",
                table: "Photos",
                sql: "([TypeId] NOT IN (1) OR [SortOrder] BETWEEN 1 AND 3) AND ([TypeId] NOT IN (2) OR [SortOrder] BETWEEN 1 AND 3) AND ([TypeId] NOT IN (3, 4) OR [SortOrder] BETWEEN 1 AND 3) AND ([TypeId] NOT IN (5) OR [SortOrder] BETWEEN 1 AND 3) AND ([TypeId] NOT IN (6) OR [SortOrder] BETWEEN 1 AND 3) AND ([TypeId] NOT IN (7) OR [SortOrder] BETWEEN 1 AND 10) AND ([TypeId] NOT IN (8) OR [SortOrder] BETWEEN 1 AND 10) AND ([TypeId] NOT IN (9) OR [SortOrder] BETWEEN 1 AND 10)");

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_CultivationCycles_CultivationCycleId",
                table: "Photos",
                column: "CultivationCycleId",
                principalTable: "CultivationCycles",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_CultivationLogs_CultivationLogId",
                table: "Photos",
                column: "CultivationLogId",
                principalTable: "CultivationLogs",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_FarmingInputItems_InputItemId",
                table: "Photos",
                column: "InputItemId",
                principalTable: "FarmingInputItems",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_HarvestLots_HarvestLotId",
                table: "Photos",
                column: "HarvestLotId",
                principalTable: "HarvestLots",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_LaneIncidents_LaneIncidentId",
                table: "Photos",
                column: "LaneIncidentId",
                principalTable: "LaneIncidents",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_NurseryBatches_NurseryBatchId",
                table: "Photos",
                column: "NurseryBatchId",
                principalTable: "NurseryBatches",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_PhotoTypes_TypeId",
                table: "Photos",
                column: "TypeId",
                principalTable: "PhotoTypes",
                principalColumn: "TypeId",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_Products_ProductId",
                table: "Photos",
                column: "ProductId",
                principalTable: "Products",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_QualityClaims_QualityClaimId",
                table: "Photos",
                column: "QualityClaimId",
                principalTable: "QualityClaims",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_Rafts_RaftId",
                table: "Photos",
                column: "RaftId",
                principalTable: "Rafts",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Photos_SeedingRecords_SeedingRecordId",
                table: "Photos",
                column: "SeedingRecordId",
                principalTable: "SeedingRecords",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.DropTable(
                name: "RaftPhotos");

            migrationBuilder.DropTable(
                name: "LaneIncidentPhotos");

            migrationBuilder.DropTable(
                name: "NurseryBatchPhotos");

            migrationBuilder.DropTable(
                name: "SeedingRecordPhotos");

            migrationBuilder.DropTable(
                name: "CyclePlanPhotos");

            migrationBuilder.DropTable(
                name: "CultivationLogPhotos");

            migrationBuilder.DropTable(
                name: "HarvestLotPhotos");

            migrationBuilder.DropTable(
                name: "QualityClaimPhotos");

            migrationBuilder.DropTable(
                name: "InputItemPhotos");

            migrationBuilder.DropTable(
                name: "ProductPhotos");

            migrationBuilder.DropTable(
                name: "LandingPhotos");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Locked until the migration commits, for the same reason as in Up.
            migrationBuilder.Sql(
                """
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [Photos] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.CreateTable(
                name: "CultivationLogPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LogId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CultivationLogPhotos", x => x.Id);
                    table.CheckConstraint("CK_CultivationLogPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_CultivationLogPhotos_CultivationLogs_LogId",
                        column: x => x.LogId,
                        principalTable: "CultivationLogs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CyclePlanPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CycleId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CyclePlanPhotos", x => x.Id);
                    table.CheckConstraint("CK_CyclePlanPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_CyclePlanPhotos_CultivationCycles_CycleId",
                        column: x => x.CycleId,
                        principalTable: "CultivationCycles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "HarvestLotPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LotId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestLotPhotos", x => x.Id);
                    table.CheckConstraint("CK_HarvestLotPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_HarvestLotPhotos_HarvestLots_LotId",
                        column: x => x.LotId,
                        principalTable: "HarvestLots",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InputItemPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InputItemPhotos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InputItemPhotos_FarmingInputItems_ItemId",
                        column: x => x.ItemId,
                        principalTable: "FarmingInputItems",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LandingPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Caption = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Section = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LandingPhotos", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "LaneIncidentPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IncidentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LaneIncidentPhotos", x => x.Id);
                    table.CheckConstraint("CK_LaneIncidentPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_LaneIncidentPhotos_LaneIncidents_IncidentId",
                        column: x => x.IncidentId,
                        principalTable: "LaneIncidents",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "NurseryBatchPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NurseryBatchId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    Phase = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_NurseryBatchPhotos", x => x.Id);
                    table.CheckConstraint("CK_NurseryBatchPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_NurseryBatchPhotos_NurseryBatches_NurseryBatchId",
                        column: x => x.NurseryBatchId,
                        principalTable: "NurseryBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    StorageKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductPhotos", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ProductPhotos_Products_ProductId",
                        column: x => x.ProductId,
                        principalTable: "Products",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "QualityClaimPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ClaimId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QualityClaimPhotos", x => x.Id);
                    table.CheckConstraint("CK_QualityClaimPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 10");
                    table.ForeignKey(
                        name: "FK_QualityClaimPhotos_QualityClaims_ClaimId",
                        column: x => x.ClaimId,
                        principalTable: "QualityClaims",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "RaftPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RaftId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RaftPhotos", x => x.Id);
                    table.CheckConstraint("CK_RaftPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_RaftPhotos_Rafts_RaftId",
                        column: x => x.RaftId,
                        principalTable: "Rafts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SeedingRecordPhotos",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SeedingRecordId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FileKey = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SeedingRecordPhotos", x => x.Id);
                    table.CheckConstraint("CK_SeedingRecordPhoto_SortOrder", "[SortOrder] BETWEEN 1 AND 3");
                    table.ForeignKey(
                        name: "FK_SeedingRecordPhotos_SeedingRecords_SeedingRecordId",
                        column: x => x.SeedingRecordId,
                        principalTable: "SeedingRecords",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Every row goes back to the table of its kind with its id; the dates of the tables that had none are dropped.
            migrationBuilder.Sql(
                """
                INSERT INTO [RaftPhotos] ([Id], [FileKey], [SortOrder], [RaftId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [RaftId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (1);
                INSERT INTO [LaneIncidentPhotos] ([Id], [FileKey], [SortOrder], [IncidentId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [LaneIncidentId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (2);
                INSERT INTO [NurseryBatchPhotos] ([Id], [FileKey], [SortOrder], [NurseryBatchId], [Phase], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [NurseryBatchId], CASE [TypeId] WHEN 3 THEN N'Start' ELSE N'Completion' END, [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (3, 4);
                INSERT INTO [SeedingRecordPhotos] ([Id], [FileKey], [SortOrder], [SeedingRecordId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [SeedingRecordId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (5);
                INSERT INTO [CyclePlanPhotos] ([Id], [FileKey], [SortOrder], [CycleId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [CultivationCycleId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (6);
                INSERT INTO [CultivationLogPhotos] ([Id], [FileKey], [SortOrder], [LogId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [CultivationLogId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (7);
                INSERT INTO [HarvestLotPhotos] ([Id], [FileKey], [SortOrder], [LotId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [Link], [SortOrder], [HarvestLotId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy] FROM [Photos] WHERE [TypeId] IN (8);
                INSERT INTO [QualityClaimPhotos] ([Id], [FileKey], [SortOrder], [ClaimId])
                SELECT [Id], [Link], [SortOrder], [QualityClaimId] FROM [Photos] WHERE [TypeId] = 9;
                INSERT INTO [InputItemPhotos] ([Id], [StorageKey], [SortOrder], [ItemId])
                SELECT [Id], [Link], [SortOrder], [InputItemId] FROM [Photos] WHERE [TypeId] = 10;
                INSERT INTO [ProductPhotos] ([Id], [StorageKey], [SortOrder], [ProductId])
                SELECT [Id], [Link], [SortOrder], [ProductId] FROM [Photos] WHERE [TypeId] = 11;
                INSERT INTO [LandingPhotos] ([Id], [Section], [StorageKey], [Caption], [SortOrder])
                SELECT [Id], [Section], [Link], [Name], [SortOrder] FROM [Photos] WHERE [TypeId] = 12;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_SeedingRecordPhotos_SeedingRecordId_SortOrder",
                table: "SeedingRecordPhotos",
                columns: new[] { "SeedingRecordId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CultivationLogPhotos_LogId_SortOrder",
                table: "CultivationLogPhotos",
                columns: new[] { "LogId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CyclePlanPhotos_CycleId_SortOrder",
                table: "CyclePlanPhotos",
                columns: new[] { "CycleId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_HarvestLotPhotos_LotId_SortOrder",
                table: "HarvestLotPhotos",
                columns: new[] { "LotId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InputItemPhotos_ItemId",
                table: "InputItemPhotos",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_LandingPhotos_Section_SortOrder",
                table: "LandingPhotos",
                columns: new[] { "Section", "SortOrder" });

            migrationBuilder.CreateIndex(
                name: "IX_LaneIncidentPhotos_IncidentId_SortOrder",
                table: "LaneIncidentPhotos",
                columns: new[] { "IncidentId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_NurseryBatchPhotos_NurseryBatchId_Phase_SortOrder",
                table: "NurseryBatchPhotos",
                columns: new[] { "NurseryBatchId", "Phase", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProductPhotos_ProductId",
                table: "ProductPhotos",
                column: "ProductId");

            migrationBuilder.CreateIndex(
                name: "IX_QualityClaimPhotos_ClaimId_SortOrder",
                table: "QualityClaimPhotos",
                columns: new[] { "ClaimId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RaftPhotos_RaftId_SortOrder",
                table: "RaftPhotos",
                columns: new[] { "RaftId", "SortOrder" },
                unique: true);

            migrationBuilder.DropTable(
                name: "Photos");

            migrationBuilder.DropTable(
                name: "PhotoTypes");
        }
    }
}
