using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Puts the user groups of the products (ProductCategories) and of the supply items (InputItemGroups) in one table, Categories, told apart by Kind (Product,
    /// InputItem); a name is unique within its kind. Hand-written: the scaffold dropped InputItemGroups without copying it. ProductCategories is renamed in place
    /// and the item groups are copied in, keeping every Id and parent link, so Products.CategoryId and FarmingInputItems.ItemGroupId stay as they are. Down
    /// copies the item groups back. RowVersion is new for the copied rows, as a rowversion cannot be written.
    /// </summary>
    public partial class OneCategoriesTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // No group is written while the two tables become one.
            migrationBuilder.Sql("""
                DECLARE @locked int;
                IF EXISTS (SELECT 1 FROM [ProductCategories] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                IF EXISTS (SELECT 1 FROM [InputItemGroups] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_FarmingInputItems_InputItemGroups_ItemGroupId",
                table: "FarmingInputItems");

            migrationBuilder.DropForeignKey(
                name: "FK_ProductCategories_ProductCategories_ParentId",
                table: "ProductCategories");

            migrationBuilder.DropForeignKey(
                name: "FK_Products_ProductCategories_CategoryId",
                table: "Products");

            migrationBuilder.DropPrimaryKey(
                name: "PK_ProductCategories",
                table: "ProductCategories");

            migrationBuilder.DropIndex(
                name: "IX_ProductCategories_Name",
                table: "ProductCategories");

            migrationBuilder.RenameTable(
                name: "ProductCategories",
                newName: "Categories");

            migrationBuilder.RenameIndex(
                name: "IX_ProductCategories_ParentId",
                table: "Categories",
                newName: "IX_Categories_ParentId");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Categories",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.Sql("UPDATE [Categories] SET [Kind] = N'Product';");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "Categories",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(10)",
                oldMaxLength: 10,
                oldNullable: true);

            migrationBuilder.Sql("""
                INSERT INTO [Categories] ([Id], [Kind], [Name], [SortOrder], [ParentId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], N'InputItem', [Name], [SortOrder], [ParentId], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy]
                FROM [InputItemGroups];
                """);

            migrationBuilder.DropTable(
                name: "InputItemGroups");

            migrationBuilder.AddPrimaryKey(
                name: "PK_Categories",
                table: "Categories",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_Categories_Kind_Name",
                table: "Categories",
                columns: new[] { "Kind", "Name" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Categories_Kind",
                table: "Categories",
                sql: "[Kind] IN (N'Product', N'InputItem')");

            migrationBuilder.AddForeignKey(
                name: "FK_Categories_Categories_ParentId",
                table: "Categories",
                column: "ParentId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_FarmingInputItems_Categories_ItemGroupId",
                table: "FarmingInputItems",
                column: "ItemGroupId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_Categories_CategoryId",
                table: "Products",
                column: "CategoryId",
                principalTable: "Categories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DECLARE @locked int; IF EXISTS (SELECT 1 FROM [Categories] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;");

            migrationBuilder.DropForeignKey(
                name: "FK_Categories_Categories_ParentId",
                table: "Categories");

            migrationBuilder.DropForeignKey(
                name: "FK_FarmingInputItems_Categories_ItemGroupId",
                table: "FarmingInputItems");

            migrationBuilder.DropForeignKey(
                name: "FK_Products_Categories_CategoryId",
                table: "Products");

            migrationBuilder.CreateTable(
                name: "InputItemGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InputItemGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InputItemGroups_InputItemGroups_ParentId",
                        column: x => x.ParentId,
                        principalTable: "InputItemGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // One statement, so a child row and its parent go in together.
            migrationBuilder.Sql("""
                INSERT INTO [InputItemGroups] ([Id], [ParentId], [Name], [SortOrder], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
                SELECT [Id], [ParentId], [Name], [SortOrder], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy]
                FROM [Categories] WHERE [Kind] = N'InputItem';
                DELETE FROM [Categories] WHERE [Kind] = N'InputItem';
                """);

            migrationBuilder.DropPrimaryKey(
                name: "PK_Categories",
                table: "Categories");

            migrationBuilder.DropIndex(
                name: "IX_Categories_Kind_Name",
                table: "Categories");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Categories_Kind",
                table: "Categories");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Categories");

            migrationBuilder.RenameTable(
                name: "Categories",
                newName: "ProductCategories");

            migrationBuilder.RenameIndex(
                name: "IX_Categories_ParentId",
                table: "ProductCategories",
                newName: "IX_ProductCategories_ParentId");

            migrationBuilder.AddPrimaryKey(
                name: "PK_ProductCategories",
                table: "ProductCategories",
                column: "Id");

            migrationBuilder.CreateIndex(
                name: "IX_ProductCategories_Name",
                table: "ProductCategories",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InputItemGroups_Name",
                table: "InputItemGroups",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InputItemGroups_ParentId",
                table: "InputItemGroups",
                column: "ParentId");

            migrationBuilder.AddForeignKey(
                name: "FK_FarmingInputItems_InputItemGroups_ItemGroupId",
                table: "FarmingInputItems",
                column: "ItemGroupId",
                principalTable: "InputItemGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ProductCategories_ProductCategories_ParentId",
                table: "ProductCategories",
                column: "ParentId",
                principalTable: "ProductCategories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Products_ProductCategories_CategoryId",
                table: "Products",
                column: "CategoryId",
                principalTable: "ProductCategories",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
