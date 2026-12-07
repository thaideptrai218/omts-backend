using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that puts the trader's cages in the table of the cooperative's cages. Every cage keeps its id, sheet, number, kg, weigher and operation id on the way up
/// and on the way down; the cooperative's cages of a sheet never hold a trader's cage; a number is unique per sheet and side. Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class OneHarvestCagesTableMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    private const string CageColumns = "[Id], '|', [LotId], '|', [SheetId], '|', [Number], '|', [Kg], '|', CONVERT(nvarchar(40), [WeighedAt], 127), '|', [WeighedByAccountId], '|', [ClientOperationId]";

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_every_cage_on_its_side()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_OneHarvestCagesTable", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);

        var (lot, sheet, product, account) = (await InsertRowAsync(db, "HarvestLots"), await InsertRowAsync(db, "HarvestLotWeighingSheets"), await InsertRowAsync(db, "Products"), await InsertRowAsync(db, "Accounts"));
        var (cooperativeCage, traderCage, operation) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        // Both sides weigh cage 1 of the sheet: the same number on each side.
        await ExecuteAsync(db, $"""
            INSERT INTO [HarvestLotCages] ([Id], [LotId], [SheetId], [Number], [ProductId], [Kg], [WeighedAt], [WeighedByAccountId], [ClientOperationId])
            VALUES ('{cooperativeCage}', '{lot}', '{sheet}', 1, '{product}', 12.345, '2026-12-01T08:00:00+07:00', '{account}', NULL);
            INSERT INTO [HarvestLotTraderCages] ([Id], [LotId], [SheetId], [Number], [Kg], [WeighedAt], [WeighedByAccountId], [ClientOperationId])
            VALUES ('{traderCage}', '{lot}', '{sheet}', 1, 12.5, '2026-12-01T08:01:00+07:00', '{account}', '{operation}');
            """);
        var oldRows = await OldRowsAsync(db);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, oldRows, sheet, product, cooperativeCage, traderCage);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows, await OldRowsAsync(db));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, oldRows, sheet, product, cooperativeCage, traderCage);
    }

    /// <summary>A number is unique per sheet and side, the side is one of the two, and a trader's cage has no product.</summary>
    [SqlServerFact]
    public async Task A_number_is_unique_per_side_and_a_trader_cage_has_no_product()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        var (lot, sheet, product, account) = (await InsertRowAsync(db, "HarvestLots"), await InsertRowAsync(db, "HarvestLotWeighingSheets"), await InsertRowAsync(db, "Products"), await InsertRowAsync(db, "Accounts"));
        string Cage(string side, int number, string productId = "NULL") =>
            $"INSERT INTO [HarvestLotCages] ([Id], [LotId], [SheetId], [Side], [Number], [ProductId], [Kg], [WeighedAt], [WeighedByAccountId]) VALUES (NEWID(), '{lot}', '{sheet}', N'{side}', {number}, {productId}, 10, SYSDATETIMEOFFSET(), '{account}')";

        await ExecuteAsync(db, Cage("Cooperative", 1, $"'{product}'"));
        await ExecuteAsync(db, Cage("Trader", 1));

        await RefusedAsync(db, "IX_HarvestLotCages_SheetId_Side_Number", Cage("Cooperative", 1));
        await RefusedAsync(db, "IX_HarvestLotCages_SheetId_Side_Number", Cage("Trader", 1));
        await RefusedAsync(db, "CK_HarvestLotCages_TraderProduct", Cage("Trader", 2, $"'{product}'"));
        await RefusedAsync(db, "CK_HarvestLotCages_Side", Cage("Other", 3));
    }

    private static async Task AssertUpAsync(OmtsDbContext db, List<string> oldRows, Guid sheet, Guid product, Guid cooperativeCage, Guid traderCage)
    {
        db.ChangeTracker.Clear();
        var rows = await TextsAsync(db, $"SELECT CONCAT(CASE [Side] WHEN N'Cooperative' THEN 'cooperative|' ELSE 'trader|' END, {CageColumns}) AS [Value] FROM [HarvestLotCages]");
        Assert.Equal(oldRows, rows.Order(StringComparer.Ordinal).ToList());

        // Each typed set and each list of the sheet holds only its own side.
        Assert.Equal([cooperativeCage], await db.HarvestLotCages.Select(c => c.Id).ToListAsync());
        Assert.Equal([traderCage], await db.HarvestLotTraderCages.Select(c => c.Id).ToListAsync());
        var loaded = await db.HarvestLotWeighingSheets.Include(s => s.Cages).Include(s => s.TraderCages).SingleAsync(s => s.Id == sheet);
        Assert.Equal((cooperativeCage, (Guid?)product, 12.345m), (loaded.Cages.Single().Id, loaded.Cages.Single().ProductId, loaded.Cages.Single().Kg));
        Assert.Equal((traderCage, 12.5m), (loaded.TraderCages.Single().Id, loaded.TraderCages.Single().Kg));
    }

    /// <summary>Each cage as text, with the side its old table gives it.</summary>
    private static async Task<List<string>> OldRowsAsync(OmtsDbContext db)
    {
        var rows = await TextsAsync(db, $"SELECT CONCAT('cooperative|', {CageColumns}) AS [Value] FROM [HarvestLotCages]");
        rows.AddRange(await TextsAsync(db, $"SELECT CONCAT('trader|', {CageColumns}) AS [Value] FROM [HarvestLotTraderCages]"));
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
