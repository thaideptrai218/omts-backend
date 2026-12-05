using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that puts the crews of the seeding sessions, the nursery batches and the harvest lots in one table. Every crew row keeps its record and its
/// employee on the way up and on the way down, and an employee is still on a record at most once. Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class OneRecordEmployeesTableMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    private const string OldRowsQuery = """
        SELECT CONCAT('seeding|', [SeedingRecordId], '|', [EmployeeId]) AS [Value] FROM [SeedingRecordEmployees]
        UNION ALL SELECT CONCAT('nursery|', [NurseryBatchId], '|', [EmployeeId]) FROM [NurseryRecordEmployees]
        UNION ALL SELECT CONCAT('harvest|', [LotId], '|', [EmployeeId]) FROM [HarvestRecordEmployees]
        """;

    private const string NewRowsQuery = """
        SELECT CONCAT(LOWER([RecordType]), '|', COALESCE([SeedingRecordId], [NurseryBatchId], [HarvestLotId]), '|', [EmployeeId]) AS [Value] FROM [RecordEmployees]
        """;

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_every_crew()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_OneRecordEmployeesTable", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);

        var (hoa, binh) = (await InsertRowAsync(db, "Employees"), await InsertRowAsync(db, "Employees"));
        var (session, batch, lot) = (await InsertRowAsync(db, "SeedingRecords"), await InsertRowAsync(db, "NurseryBatches"), await InsertRowAsync(db, "HarvestLots"));
        await ExecuteAsync(db, $"""
            INSERT INTO [SeedingRecordEmployees] ([SeedingRecordId], [EmployeeId]) VALUES ('{session}', '{hoa}'), ('{session}', '{binh}');
            INSERT INTO [NurseryRecordEmployees] ([NurseryBatchId], [EmployeeId]) VALUES ('{batch}', '{hoa}');
            INSERT INTO [HarvestRecordEmployees] ([LotId], [EmployeeId]) VALUES ('{lot}', '{hoa}'), ('{lot}', '{binh}');
            """);
        var oldRows = await RowsAsync(db, OldRowsQuery);
        Assert.Equal(5, oldRows.Count);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, oldRows, session, batch, lot, hoa, binh);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows, await RowsAsync(db, OldRowsQuery));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, oldRows, session, batch, lot, hoa, binh);
    }

    /// <summary>A row names exactly the record of its kind, and an employee is on a record at most once, though the same employee may be on records of every kind.</summary>
    [SqlServerFact]
    public async Task The_table_takes_one_record_of_the_kind_and_an_employee_once_per_record()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        var (hoa, binh) = (await InsertRowAsync(db, "Employees"), await InsertRowAsync(db, "Employees"));
        var (session, batch, lot) = (await InsertRowAsync(db, "SeedingRecords"), await InsertRowAsync(db, "NurseryBatches"), await InsertRowAsync(db, "HarvestLots"));
        string Row(string type, string? seeding = null, string? nursery = null, string? harvest = null, Guid? employee = null) =>
            $"INSERT INTO [RecordEmployees] ([Id], [RecordType], [SeedingRecordId], [NurseryBatchId], [HarvestLotId], [EmployeeId]) VALUES (NEWID(), N'{type}', {Value(seeding)}, {Value(nursery)}, {Value(harvest)}, '{employee ?? hoa}')";

        await ExecuteAsync(db, Row("Seeding", seeding: session.ToString()));
        await ExecuteAsync(db, Row("Nursery", nursery: batch.ToString()));
        await ExecuteAsync(db, Row("Harvest", harvest: lot.ToString()));

        await RefusedAsync(db, "IX_RecordEmployees_SeedingRecordId_EmployeeId", Row("Seeding", seeding: session.ToString()));
        await RefusedAsync(db, "IX_RecordEmployees_NurseryBatchId_EmployeeId", Row("Nursery", nursery: batch.ToString()));
        await RefusedAsync(db, "IX_RecordEmployees_HarvestLotId_EmployeeId", Row("Harvest", harvest: lot.ToString()));
        await RefusedAsync(db, "CK_RecordEmployees_Record", Row("Seeding", employee: binh));
        await RefusedAsync(db, "CK_RecordEmployees_Record", Row("Seeding", nursery: batch.ToString(), employee: binh));
        await RefusedAsync(db, "CK_RecordEmployees_Record", Row("Harvest", seeding: session.ToString(), harvest: lot.ToString(), employee: binh));
        await RefusedAsync(db, "CK_RecordEmployees_Record", Row("Other", seeding: session.ToString(), employee: binh));
        await RefusedAsync(db, "FK_RecordEmployees_HarvestLots_HarvestLotId", Row("Harvest", harvest: Guid.NewGuid().ToString(), employee: binh));
    }

    private static async Task AssertUpAsync(OmtsDbContext db, List<string> oldRows, Guid session, Guid batch, Guid lot, Guid hoa, Guid binh)
    {
        db.ChangeTracker.Clear();
        Assert.Equal(oldRows, await RowsAsync(db, NewRowsQuery));
        Assert.Equal(new[] { hoa, binh }.Order(), (await db.SeedingRecordEmployees.Where(c => c.SeedingRecordId == session).Select(c => c.EmployeeId).ToListAsync()).Order());
        Assert.Equal([hoa], await db.NurseryRecordEmployees.Where(c => c.NurseryBatchId == batch).Select(c => c.EmployeeId).ToListAsync());
        Assert.Equal(new[] { hoa, binh }.Order(), (await db.HarvestRecordEmployees.Where(c => c.LotId == lot).Select(c => c.EmployeeId).ToListAsync()).Order());
    }

    private static string Value(string? id) => id is null ? "NULL" : $"'{id}'";

    /// <summary>A row with only its required columns filled: its own foreign keys and checks are off, the crews only need the id to exist.</summary>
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

    private static async Task<List<string>> RowsAsync(OmtsDbContext db, string sql) => (await TextsAsync(db, sql)).Order(StringComparer.Ordinal).ToList();

    /// <summary>The queries are built from fixed names and ids of this test.</summary>
    private static Task<List<string>> TextsAsync(OmtsDbContext db, string sql) => db.Database.SqlQueryRaw<string>(sql).ToListAsync();

    private static Task<int> ExecuteAsync(OmtsDbContext db, string sql) => db.Database.ExecuteSqlRawAsync(sql);

    private static async Task<List<string>> SchemaAsync(OmtsDbContext db) =>
        (await db.Database.SqlQueryRaw<string>(SchemaQuery).ToListAsync()).Order(StringComparer.Ordinal).ToList();
}
