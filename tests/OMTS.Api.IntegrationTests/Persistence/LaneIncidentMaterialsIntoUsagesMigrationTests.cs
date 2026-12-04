using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that drops LaneIncidentMaterials and puts the repair on the usage row. Every repair keeps its materials on the way up and on the way down,
/// and a usage entered on the raft directly stays without a repair. Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class LaneIncidentMaterialsIntoUsagesMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    /// <summary>The old rows without their own id, which nothing references and Down makes anew.</summary>
    private const string OldRowsQuery = """
        SELECT CONCAT([IncidentId], '|', [MaterialUsageId], '|', [ItemId], '|', [Quantity], '|', [IssueId]) AS [Value] FROM [LaneIncidentMaterials]
        """;

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_the_materials_of_every_repair()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var previous = await MigrateToPreviousAsync(db, migrator);
        var oldSchema = await SchemaAsync(db);

        var (repair, otherRepair) = (await InsertRowAsync(db, "LaneIncidents"), await InsertRowAsync(db, "LaneIncidents"));
        await ExecuteAsync(db, "UPDATE [LaneIncidents] SET [Kind] = N'Repaired'"); // read back through EF as an enum
        var (rope, buoy, direct) = (await InsertRowAsync(db, "MaterialUsages"), await InsertRowAsync(db, "MaterialUsages"), await InsertRowAsync(db, "MaterialUsages"));
        await LinkAsync(db, repair, rope);
        await LinkAsync(db, repair, buoy);
        var issue = await InsertRowAsync(db, "InputIssues");
        await ExecuteAsync(db, $"UPDATE [MaterialUsages] SET [IssueId] = '{issue}' WHERE [Id] = '{buoy}'");
        await ExecuteAsync(db, $"UPDATE [LaneIncidentMaterials] SET [IssueId] = '{issue}' WHERE [MaterialUsageId] = '{buoy}'");
        var oldRows = await TextsAsync(db, OldRowsQuery);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, repair, otherRepair, rope, buoy, direct, issue);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows.Order(StringComparer.Ordinal), (await TextsAsync(db, OldRowsQuery)).Order(StringComparer.Ordinal));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, repair, otherRepair, rope, buoy, direct, issue);
    }

    /// <summary>A usage under two repairs cannot keep both links on the usage row: the migration stops and changes nothing.</summary>
    [SqlServerFact]
    public async Task Up_stops_when_one_usage_is_listed_under_two_repairs()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        await MigrateToPreviousAsync(db, migrator);
        var usage = await InsertRowAsync(db, "MaterialUsages");
        await LinkAsync(db, await InsertRowAsync(db, "LaneIncidents"), usage);
        await LinkAsync(db, await InsertRowAsync(db, "LaneIncidents"), usage);

        var refused = await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => migrator.MigrateAsync());

        Assert.Contains("linked to two lane incidents", refused.Message);
        Assert.Equal(2, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [LaneIncidentMaterials]").SingleAsync());
    }

    private static async Task AssertUpAsync(OmtsDbContext db, Guid repair, Guid otherRepair, Guid rope, Guid buoy, Guid direct, Guid issue)
    {
        db.ChangeTracker.Clear();
        var incident = await db.LaneIncidents.AsNoTracking().Include(i => i.Materials).SingleAsync(i => i.Id == repair);
        Assert.Equal(new[] { buoy, rope }.Order(), incident.Materials.Select(m => m.Id).Order());
        Assert.Equal(issue, incident.Materials.Single(m => m.Id == buoy).IssueId);
        Assert.Empty((await db.LaneIncidents.AsNoTracking().Include(i => i.Materials).SingleAsync(i => i.Id == otherRepair)).Materials);
        Assert.Null((await db.MaterialUsages.AsNoTracking().SingleAsync(u => u.Id == direct)).LaneIncidentId);
    }

    private static async Task<string> MigrateToPreviousAsync(OmtsDbContext db, IMigrator migrator)
    {
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_LaneIncidentMaterialsIntoUsages", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        return previous;
    }

    /// <summary>
    /// Lists a usage under a repair the way the old code did: a copy of its item, quantity and issue. The usage first gets a real item, as the copy's
    /// foreign keys are checked here and again when Down writes the copy back.
    /// </summary>
    private static async Task LinkAsync(OmtsDbContext db, Guid incident, Guid usage)
    {
        var item = await InsertRowAsync(db, "FarmingInputItems");
        await ExecuteAsync(db, $"""
            UPDATE [MaterialUsages] SET [ItemId] = '{item}' WHERE [Id] = '{usage}';
            INSERT INTO [LaneIncidentMaterials] ([Id], [IncidentId], [MaterialUsageId], [ItemId], [Quantity], [IssueId])
            SELECT NEWID(), '{incident}', [Id], [ItemId], [Quantity], [IssueId] FROM [MaterialUsages] WHERE [Id] = '{usage}';
            """);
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
            "nvarchar" => "LEFT(CONVERT(nvarchar(36), NEWID()), 8)", // unique, for the code and name indexes

            "datetimeoffset" => "SYSDATETIMEOFFSET()",
            "date" => "'2026-01-01'",
            "time" => "'08:00'",
            _ => "1",
        });
        await ExecuteAsync(db, $"ALTER TABLE [{table}] NOCHECK CONSTRAINT ALL");
        await ExecuteAsync(db, $"INSERT INTO [{table}] ([Id]{string.Concat(columns.Select(c => $", [{c[0]}]"))}) VALUES ('{id}'{string.Concat(values.Select(v => ", " + v))})");
        return id;
    }

    /// <summary>The queries are built from fixed names and ids of this test.</summary>
    private static Task<List<string>> TextsAsync(OmtsDbContext db, string sql) => db.Database.SqlQueryRaw<string>(sql).ToListAsync();

    private static Task<int> ExecuteAsync(OmtsDbContext db, string sql) => db.Database.ExecuteSqlRawAsync(sql);

    private static async Task<List<string>> SchemaAsync(OmtsDbContext db) =>
        (await db.Database.SqlQueryRaw<string>(SchemaQuery).ToListAsync()).Order(StringComparer.Ordinal).ToList();
}
