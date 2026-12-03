using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Features.Files;
using OMTS.Domain.Entities.Platform;
using OMTS.Infrastructure.Persistence;
using OMTS.Infrastructure.Persistence.Queries;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that puts every photo in one table, with a row in each of the eleven tables it replaces. Every row keeps its id, its file key, its owner and its dates on the way up and on the way down:
/// the orphan file clean-up deletes the file of a row that went missing. Runs only with OMTS_TEST_SQLSERVER set, like the other migration tests.
/// </summary>
public class OnePhotosTableMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    /// <summary>An old table with the owner column it had and the one it has now; <see cref="Dated"/> when it already kept who saved the row and when.</summary>
    private sealed record Kind(string OldTable, string Parent, string OldOwner, string Owner, int TypeId, string KeyColumn, bool Dated, string? Phase = null);

    private static readonly Kind[] Kinds =
    [
        new("RaftPhotos", "Rafts", "RaftId", "RaftId", PhotoTypeIds.Raft, "FileKey", true),
        new("LaneIncidentPhotos", "LaneIncidents", "IncidentId", "LaneIncidentId", PhotoTypeIds.LaneIncident, "FileKey", true),
        new("NurseryBatchPhotos", "NurseryBatches", "NurseryBatchId", "NurseryBatchId", PhotoTypeIds.NurseryStart, "FileKey", true, "Start"),
        new("NurseryBatchPhotos", "NurseryBatches", "NurseryBatchId", "NurseryBatchId", PhotoTypeIds.NurseryCompletion, "FileKey", true, "Completion"),
        new("SeedingRecordPhotos", "SeedingRecords", "SeedingRecordId", "SeedingRecordId", PhotoTypeIds.Seeding, "FileKey", true),
        new("CyclePlanPhotos", "CultivationCycles", "CycleId", "CultivationCycleId", PhotoTypeIds.CyclePlan, "FileKey", true),
        new("CultivationLogPhotos", "CultivationLogs", "LogId", "CultivationLogId", PhotoTypeIds.CultivationLog, "FileKey", true),
        new("HarvestLotPhotos", "HarvestLots", "LotId", "HarvestLotId", PhotoTypeIds.HarvestLot, "FileKey", true),
        new("QualityClaimPhotos", "QualityClaims", "ClaimId", "QualityClaimId", PhotoTypeIds.QualityClaim, "FileKey", false),
        new("InputItemPhotos", "FarmingInputItems", "ItemId", "InputItemId", PhotoTypeIds.InputItem, "StorageKey", false),
        new("ProductPhotos", "Products", "ProductId", "ProductId", PhotoTypeIds.Product, "StorageKey", false),
    ];

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_every_photo_of_every_kind()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_OnePhotosTable", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);

        var owners = new Dictionary<string, Guid>();
        foreach (var parent in Kinds.Select(k => k.Parent).Distinct())
        {
            owners[parent] = await InsertParentAsync(db, parent);
        }

        var (createdBy, updatedBy) = (Guid.NewGuid(), Guid.NewGuid());
        var ids = Kinds.ToDictionary(k => k.TypeId, _ => Guid.NewGuid());
        foreach (var kind in Kinds)
        {
            var extra = kind.Phase is null ? "" : ", [Phase]";
            var extraValue = kind.Phase is null ? "" : $", N'{kind.Phase}'";
            var dates = kind.Dated ? ", [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy]" : "";
            var dateValues = kind.Dated ? $", '2026-01-02T03:04:05+07:00', '{createdBy}', '2026-02-03T04:05:06+07:00', '{updatedBy}'" : "";
            await ExecuteAsync(db, $"INSERT INTO [{kind.OldTable}] ([Id], [{kind.OldOwner}], [{kind.KeyColumn}], [SortOrder]{extra}{dates}) VALUES ('{ids[kind.TypeId]}', '{owners[kind.Parent]}', N'{KeyOf(kind)}', 2{extraValue}{dateValues})");
        }

        var landing = Guid.NewGuid();
        await ExecuteAsync(db, $"INSERT INTO [LandingPhotos] ([Id], [Section], [StorageKey], [Caption], [SortOrder]) VALUES ('{landing}', N'Gallery', N'landing-photos/a.jpg', N'Bè hàu', 0)");
        var oldRows = await OldRowsAsync(db, ids, owners);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, ids, owners, landing, createdBy, updatedBy);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows, await OldRowsAsync(db, ids, owners));
        Assert.Equal(1, await ScalarAsync(db, $"SELECT COUNT(*) AS [Value] FROM [LandingPhotos] WHERE [Id] = '{landing}' AND [Section] = N'Gallery' AND [StorageKey] = N'landing-photos/a.jpg' AND [Caption] = N'Bè hàu' AND [SortOrder] = 0"));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, ids, owners, landing, createdBy, updatedBy);
    }

    /// <summary>The database refuses a photo without its owner, with the owner of another kind, with two owners, of an unknown kind, of a slot out of range or taken; two kinds may hold the same slot.</summary>
    [SqlServerFact]
    public async Task The_table_takes_one_owner_of_the_kind_and_one_photo_per_slot()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        var raft = await InsertParentAsync(db, "Rafts");
        var lot = await InsertParentAsync(db, "HarvestLots");
        var batch = await InsertParentAsync(db, "NurseryBatches");
        var item = await InsertParentAsync(db, "FarmingInputItems");

        await ExecuteAsync(db, Insert(PhotoTypeIds.Raft, 1, $"[RaftId]='{raft}'"));
        await ExecuteAsync(db, Insert(PhotoTypeIds.HarvestLot, 10, $"[HarvestLotId]='{lot}'"));
        await ExecuteAsync(db, Insert(PhotoTypeIds.NurseryStart, 1, $"[NurseryBatchId]='{batch}'"));
        await ExecuteAsync(db, Insert(PhotoTypeIds.NurseryCompletion, 1, $"[NurseryBatchId]='{batch}'"));
        await ExecuteAsync(db, Insert(PhotoTypeIds.Landing, 0, "[Section]=N'Gallery'"));

        // Input items and products only order their photos, so two may share an order.
        await ExecuteAsync(db, Insert(PhotoTypeIds.InputItem, 0, $"[InputItemId]='{item}'"));
        await ExecuteAsync(db, Insert(PhotoTypeIds.InputItem, 0, $"[InputItemId]='{item}'"));

        await RefusedAsync(db, "CK_Photos_Owner", Insert(PhotoTypeIds.Raft, 2));
        await RefusedAsync(db, "CK_Photos_Owner", Insert(PhotoTypeIds.Raft, 2, $"[HarvestLotId]='{lot}'"));
        await RefusedAsync(db, "CK_Photos_Owner", Insert(PhotoTypeIds.Raft, 2, $"[RaftId]='{raft}'", $"[HarvestLotId]='{lot}'"));
        await RefusedAsync(db, "CK_Photos_Owner", Insert(PhotoTypeIds.Raft, 2, $"[RaftId]='{raft}'", "[Section]=N'Gallery'"));
        await RefusedAsync(db, "CK_Photos_Owner", Insert(PhotoTypeIds.Landing, 1));
        await RefusedAsync(db, "FK_Photos_PhotoTypes_TypeId", Insert(99, 1));
        await RefusedAsync(db, "FK_Photos_Rafts_RaftId", Insert(PhotoTypeIds.Raft, 2, $"[RaftId]='{Guid.NewGuid()}'"));
        await RefusedAsync(db, "CK_Photos_SortOrder", Insert(PhotoTypeIds.Raft, 4, $"[RaftId]='{raft}'"));
        await RefusedAsync(db, "CK_Photos_SortOrder", Insert(PhotoTypeIds.Raft, 0, $"[RaftId]='{raft}'"));
        await RefusedAsync(db, "CK_Photos_SortOrder", Insert(PhotoTypeIds.HarvestLot, 11, $"[HarvestLotId]='{lot}'"));
        await RefusedAsync(db, "IX_Photos_RaftId_SortOrder", Insert(PhotoTypeIds.Raft, 1, $"[RaftId]='{raft}'"));
        await RefusedAsync(db, "IX_Photos_NurseryBatchId_TypeId_SortOrder", Insert(PhotoTypeIds.NurseryStart, 1, $"[NurseryBatchId]='{batch}'"));
    }

    private static async Task AssertUpAsync(OmtsDbContext db, Dictionary<int, Guid> ids, Dictionary<string, Guid> owners, Guid landing, Guid createdBy, Guid updatedBy)
    {
        db.ChangeTracker.Clear();
        Assert.Equal(Kinds.Length + 1, await db.Photos.CountAsync());
        Assert.Equal(12, await db.PhotoTypes.CountAsync());
        foreach (var kind in Kinds)
        {
            Assert.Equal(1, await ScalarAsync(db, $"SELECT COUNT(*) AS [Value] FROM [Photos] WHERE [Id] = '{ids[kind.TypeId]}' AND [TypeId] = {kind.TypeId} AND [{kind.Owner}] = '{owners[kind.Parent]}' AND [Link] = N'{KeyOf(kind)}' AND [SortOrder] = 2 AND [Name] IS NULL"));
            var photo = await db.Photos.AsNoTracking().SingleAsync(p => p.Id == ids[kind.TypeId]);
            if (kind.Dated)
            {
                Assert.Equal((DateTimeOffset.Parse("2026-01-02T03:04:05+07:00"), createdBy, DateTimeOffset.Parse("2026-02-03T04:05:06+07:00"), updatedBy), (photo.CreatedAt, photo.CreatedBy, photo.UpdatedAt, photo.UpdatedBy));
            }
        }

        var picture = await db.LandingPhotos.AsNoTracking().SingleAsync();
        Assert.Equal((landing, "landing-photos/a.jpg", "Bè hàu", 0), (picture.Id, picture.FileKey, picture.Name, picture.SortOrder));

        // The clean-up reads each kind apart: a kind that read another's rows, or none, would delete files in use.
        var references = new StoredFileReferenceQuery(db);
        foreach (var kind in Kinds.Where(k => CategoryOf.ContainsKey(k.TypeId)))
        {
            Assert.Equal([KeyOf(kind)], await references.ReferencedKeysAsync(CategoryOf[kind.TypeId], default));
        }

        Assert.Equal(["landing-photos/a.jpg"], await references.ReferencedKeysAsync(FileCategories.LandingPhotos, default));
    }

    private static readonly Dictionary<int, string> CategoryOf = new()
    {
        [PhotoTypeIds.Raft] = FileCategories.RaftPhotos, [PhotoTypeIds.LaneIncident] = FileCategories.LaneIncidentPhotos, [PhotoTypeIds.NurseryStart] = FileCategories.NurseryStartPhotos,
        [PhotoTypeIds.NurseryCompletion] = FileCategories.NurseryCompletionPhotos, [PhotoTypeIds.Seeding] = FileCategories.SeedingPhotos, [PhotoTypeIds.CyclePlan] = FileCategories.CyclePlanPhotos,
        [PhotoTypeIds.CultivationLog] = FileCategories.CultivationLogPhotos, [PhotoTypeIds.HarvestLot] = FileCategories.HarvestLotPhotos, [PhotoTypeIds.QualityClaim] = FileCategories.QualityClaimPhotos,
    };

    private static string KeyOf(Kind kind) => $"kind-{kind.TypeId}/a.jpg";

    private static string Insert(int typeId, int sortOrder, params string[] values)
    {
        var pairs = values.Select(v => v.Split('=', 2)).ToList();
        return $"INSERT INTO [Photos] ([Id], [TypeId], [Link], [SortOrder], [CreatedAt]{string.Concat(pairs.Select(p => ", " + p[0]))}) VALUES (NEWID(), {typeId}, N'k', {sortOrder}, SYSDATETIMEOFFSET(){string.Concat(pairs.Select(p => ", " + p[1]))})";
    }

    private static async Task RefusedAsync(OmtsDbContext db, string rule, string sql) =>
        Assert.Contains(rule, (await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => ExecuteAsync(db, sql))).Message);

    /// <summary>Each old row as text, with the columns the old table has.</summary>
    private static async Task<List<string>> OldRowsAsync(OmtsDbContext db, Dictionary<int, Guid> ids, Dictionary<string, Guid> owners)
    {
        var rows = new List<string>();
        foreach (var kind in Kinds)
        {
            var dates = kind.Dated ? ", '|', CONVERT(nvarchar(40), [CreatedAt], 127), '|', [CreatedBy], '|', CONVERT(nvarchar(40), [UpdatedAt], 127), '|', [UpdatedBy]" : "";
            var phase = kind.Phase is null ? "" : ", '|', [Phase]";
            rows.AddRange(await TextsAsync(db,
                $"SELECT CONCAT('{kind.OldTable}|', [{kind.OldOwner}], '|', [{kind.KeyColumn}], '|', [SortOrder]{phase}{dates}) AS [Value] FROM [{kind.OldTable}] WHERE [Id] = '{ids[kind.TypeId]}' AND [{kind.OldOwner}] = '{owners[kind.Parent]}'"));
        }

        return rows;
    }

    /// <summary>A row with only its required columns filled: its own foreign keys and checks are off, the photos only need the id to exist.</summary>
    private static async Task<Guid> InsertParentAsync(OmtsDbContext db, string table)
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
            "nvarchar" => "N'x'",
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

    private static Task<int> ScalarAsync(OmtsDbContext db, string sql) => db.Database.SqlQueryRaw<int>(sql).SingleAsync();
}
