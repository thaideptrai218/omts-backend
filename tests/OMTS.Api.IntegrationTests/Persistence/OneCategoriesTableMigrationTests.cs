using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that puts the product groups and the supply item groups in one table. Every group keeps its id, name, order, parent and audit columns on the
/// way up and on the way down, the products and items keep their group, and a name is unique within its kind only. Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class OneCategoriesTableMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    private const string GroupColumns = "[Id], '|', [Name], '|', [SortOrder], '|', [ParentId], '|', CONVERT(nvarchar(40), [CreatedAt], 127), '|', [CreatedBy], '|', CONVERT(nvarchar(40), [UpdatedAt], 127), '|', [UpdatedBy]";

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_every_group_and_the_group_of_every_product_and_item()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_OneCategoriesTable", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);

        var (oysters, spat, materials, ropes) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (product, item) = (await InsertRowAsync(db, "Products"), await InsertRowAsync(db, "FarmingInputItems"));
        await ExecuteAsync(db, $"""
            INSERT INTO [ProductCategories] ([Id], [Name], [SortOrder], [CreatedAt], [CreatedBy]) VALUES ('{oysters}', N'Hàu', 1, '2026-01-02T03:04:05+07:00', '{product}');
            INSERT INTO [ProductCategories] ([Id], [Name], [SortOrder], [ParentId], [CreatedAt], [UpdatedAt]) VALUES ('{spat}', N'Hàu giống', 2, '{oysters}', '2026-01-02T03:04:05+07:00', '2026-02-03T04:05:06+07:00');
            INSERT INTO [InputItemGroups] ([Id], [Name], [SortOrder], [CreatedAt]) VALUES ('{materials}', N'Hàu', 1, '2026-01-02T03:04:05+07:00');
            INSERT INTO [InputItemGroups] ([Id], [Name], [SortOrder], [ParentId], [CreatedAt], [UpdatedBy]) VALUES ('{ropes}', N'Dây', 2, '{materials}', '2026-01-02T03:04:05+07:00', '{item}');
            UPDATE [Products] SET [CategoryId] = '{spat}' WHERE [Id] = '{product}';
            UPDATE [FarmingInputItems] SET [ItemGroupId] = '{ropes}' WHERE [Id] = '{item}';
            """);
        var oldRows = await OldRowsAsync(db);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, oldRows, product, item, spat, ropes);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows, await OldRowsAsync(db));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, oldRows, product, item, spat, ropes);
    }

    /// <summary>A name is unique within its kind, the same name may be a product group and an item group, and the kind is one of the two.</summary>
    [SqlServerFact]
    public async Task A_name_is_unique_within_its_kind_only()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        string Group(string kind, string name) => $"INSERT INTO [Categories] ([Id], [Kind], [Name], [SortOrder], [CreatedAt]) VALUES (NEWID(), N'{kind}', N'{name}', 0, SYSDATETIMEOFFSET())";

        await ExecuteAsync(db, Group("Product", "Hàu"));
        await ExecuteAsync(db, Group("InputItem", "Hàu"));

        await RefusedAsync(db, "IX_Categories_Kind_Name", Group("Product", "Hàu"));
        await RefusedAsync(db, "IX_Categories_Kind_Name", Group("InputItem", "Hàu"));
        await RefusedAsync(db, "CK_Categories_Kind", Group("Other", "Hàu"));
    }

    private static async Task AssertUpAsync(OmtsDbContext db, List<string> oldRows, Guid product, Guid item, Guid spat, Guid ropes)
    {
        db.ChangeTracker.Clear();
        var rows = await TextsAsync(db, $"SELECT CONCAT(CASE [Kind] WHEN N'Product' THEN 'product|' ELSE 'item|' END, {GroupColumns}) AS [Value] FROM [Categories]");
        Assert.Equal(oldRows, rows.Order(StringComparer.Ordinal).ToList());

        Assert.Equal(["Hàu", "Hàu giống"], (await db.ProductCategories.Select(c => c.Name).ToListAsync()).Order(StringComparer.Ordinal));
        Assert.Equal(["Dây", "Hàu"], (await db.InputItemGroups.Select(c => c.Name).ToListAsync()).Order(StringComparer.Ordinal));
        Assert.Equal("Hàu", (await db.InputItemGroups.Include(c => c.Parent).SingleAsync(c => c.Id == ropes)).Parent!.Name);
        Assert.Equal(spat, await db.Products.Where(p => p.Id == product).Select(p => p.CategoryId).SingleAsync());
        Assert.Equal(ropes, await db.FarmingInputItems.Where(i => i.Id == item).Select(i => i.ItemGroupId).SingleAsync());
    }

    /// <summary>Each group as text, with the kind its old table gives it.</summary>
    private static async Task<List<string>> OldRowsAsync(OmtsDbContext db)
    {
        var rows = await TextsAsync(db, $"SELECT CONCAT('product|', {GroupColumns}) AS [Value] FROM [ProductCategories]");
        rows.AddRange(await TextsAsync(db, $"SELECT CONCAT('item|', {GroupColumns}) AS [Value] FROM [InputItemGroups]"));
        return rows.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A row with only its required columns filled: its own foreign keys and checks are off, the test only needs the id to exist.</summary>
    private static async Task<Guid> InsertRowAsync(OmtsDbContext db, string table)
    {
        var id = Guid.NewGuid();
        var required = await TextsAsync(db, $"""
            SELECT CONCAT(c.name, ':', TYPE_NAME(c.user_type_id)) AS [Value] FROM sys.columns c
            WHERE c.object_id = OBJECT_ID('{table}') AND c.is_nullable = 0 AND c.is_identity = 0 AND c.is_computed = 0 AND c.name <> 'Id' AND TYPE_NAME(c.user_type_id) <> 'timestamp'
            """);
        var columns = required.Select(r => r.Split(':')).ToList();
        var values = columns.Select(c => c[1] switch
        {
            "uniqueidentifier" => "NEWID()",
            "nvarchar" => "LEFT(CONVERT(nvarchar(36), NEWID()), 8)", // unique, for the code indexes
            "datetimeoffset" => "SYSDATETIMEOFFSET()",
            "date" => "'2026-01-01'",
            "time" => "'08:00'",
            _ => "1",
        });
        await ExecuteAsync(db, $"ALTER TABLE [{table}] NOCHECK CONSTRAINT ALL");
        await ExecuteAsync(db, $"INSERT INTO [{table}] ([Id]{string.Concat(columns.Select(c => $", [{c[0]}]"))}) VALUES ('{id}'{string.Concat(values.Select(v => ", " + v))})");
        return id;
    }

    private static async Task RefusedAsync(OmtsDbContext db, string rule, string sql) =>
        Assert.Contains(rule, (await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => ExecuteAsync(db, sql))).Message);

    /// <summary>The queries are built from fixed names and ids of this test.</summary>
    private static Task<List<string>> TextsAsync(OmtsDbContext db, string sql) => db.Database.SqlQueryRaw<string>(sql).ToListAsync();

    private static Task<int> ExecuteAsync(OmtsDbContext db, string sql) => db.Database.ExecuteSqlRawAsync(sql);

    private static async Task<List<string>> SchemaAsync(OmtsDbContext db) =>
        (await db.Database.SqlQueryRaw<string>(SchemaQuery).ToListAsync()).Order(StringComparer.Ordinal).ToList();
}
