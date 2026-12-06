using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that drops the app push devices (notifications go through Zalo ZNS/OA). Up drops the table also when it holds rows; Down gives back the
/// same empty table with its indexes and foreign keys (the rows are not restored). Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class DropPushDevicesMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    [SqlServerFact]
    public async Task Up_drops_the_table_with_its_rows_and_down_gives_back_the_same_empty_table()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_DropPushDevices", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);
        // A row whose account and session do not exist: its foreign keys are off, Up only has to drop it.
        await db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE [PushDevices] NOCHECK CONSTRAINT ALL;
            INSERT INTO [PushDevices] ([Id], [AccountId], [LoginSessionId], [Token], [Platform], [PermissionGranted], [RegisteredAt], [LastSeenAt])
            VALUES (NEWID(), NEWID(), NEWID(), N'ExponentPushToken[qa]', N'android', 1, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET());
            """);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        Assert.DoesNotContain(upSchema, s => s.Contains("PushDevices", StringComparison.Ordinal));

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [PushDevices]").SingleAsync());

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
    }

    private static async Task<List<string>> SchemaAsync(OmtsDbContext db) =>
        (await db.Database.SqlQueryRaw<string>(SchemaQuery).ToListAsync()).Order(StringComparer.Ordinal).ToList();
}
