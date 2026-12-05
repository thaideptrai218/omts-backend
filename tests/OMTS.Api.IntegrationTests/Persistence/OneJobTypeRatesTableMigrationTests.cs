using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Infrastructure.Persistence;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that puts the hourly and the shift rates of the job types in one table. Every rate keeps its id, job type, amount, date and audit columns on
/// the way up and on the way down, and the table still takes one rate of a kind per job type and date. Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class OneJobTypeRatesTableMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.precision, ' ', c.scale, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    private const string CommonColumns = "[Id], '|', [JobTypeId], '|', [EffectiveFrom], '|', [EnteredByAccountId], '|', CONVERT(nvarchar(40), [CreatedAt], 127), '|', [CreatedBy], '|', CONVERT(nvarchar(40), [UpdatedAt], 127), '|', [UpdatedBy]";

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_every_hourly_and_shift_rate()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_OneJobTypeRatesTable", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);

        var (jobType, owner) = (await InsertRowAsync(db, "JobTypes"), await InsertRowAsync(db, "Accounts"));
        var (hourly, raised, shift) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecuteAsync(db, $"""
            INSERT INTO [PayRates] ([Id], [JobTypeId], [HourlyRate], [EffectiveFrom], [EnteredByAccountId], [CreatedAt], [CreatedBy])
            VALUES ('{hourly}', '{jobType}', 30000, '2026-01-01', '{owner}', '2026-01-02T03:04:05+07:00', '{owner}');
            INSERT INTO [PayRates] ([Id], [JobTypeId], [HourlyRate], [EffectiveFrom], [EnteredByAccountId], [CreatedAt], [UpdatedAt], [UpdatedBy])
            VALUES ('{raised}', '{jobType}', 35000, '2026-03-01', '{owner}', '2026-02-01T08:00:00+07:00', '2026-02-02T09:00:00+07:00', '{owner}');
            INSERT INTO [ShiftRates] ([Id], [JobTypeId], [Amount], [EffectiveFrom], [EnteredByAccountId], [CreatedAt])
            VALUES ('{shift}', '{jobType}', 300000, '2026-01-01', '{owner}', '2026-01-02T03:04:05+07:00');
            """);
        var oldRows = await OldRowsAsync(db);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, jobType, hourly, raised, shift, oldRows);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows, await OldRowsAsync(db));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, jobType, hourly, raised, shift, oldRows);
    }

    /// <summary>One rate of a kind per job type and date, an hourly and a shift rate may share a date, and an amount must be above zero.</summary>
    [SqlServerFact]
    public async Task The_table_takes_one_rate_of_a_kind_per_job_type_and_date_and_only_a_positive_amount()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        var (jobType, owner) = (await InsertRowAsync(db, "JobTypes"), await InsertRowAsync(db, "Accounts"));
        string Rate(string kind, string amount, string date = "2026-01-01") =>
            $"INSERT INTO [JobTypeRates] ([Id], [JobTypeId], [Kind], [Amount], [EffectiveFrom], [EnteredByAccountId], [CreatedAt]) VALUES (NEWID(), '{jobType}', N'{kind}', {amount}, '{date}', '{owner}', SYSDATETIMEOFFSET())";

        await ExecuteAsync(db, Rate("Hour", "30000"));
        await ExecuteAsync(db, Rate("Shift", "300000"));

        await RefusedAsync(db, "IX_JobTypeRates_JobTypeId_Kind_EffectiveFrom", Rate("Hour", "40000"));
        await RefusedAsync(db, "IX_JobTypeRates_JobTypeId_Kind_EffectiveFrom", Rate("Shift", "400000"));
        await RefusedAsync(db, "CK_JobTypeRates_Amount", Rate("Hour", "0", "2026-02-01"));
        await RefusedAsync(db, "CK_JobTypeRates_Amount", Rate("Shift", "NULL", "2026-02-01"));
        await RefusedAsync(db, "CK_JobTypeRates_Kind", Rate("Day", "1", "2026-02-01"));
        await RefusedAsync(db, "FK_JobTypeRates_JobTypes_JobTypeId", Rate("Hour", "1", "2026-02-01").Replace(jobType.ToString(), Guid.NewGuid().ToString()));
    }

    private static async Task AssertUpAsync(OmtsDbContext db, Guid jobType, Guid hourly, Guid raised, Guid shift, List<string> oldRows)
    {
        db.ChangeTracker.Clear();
        var rows = await TextsAsync(db, $"SELECT CONCAT(CASE [Kind] WHEN N'Hour' THEN 'hour|' ELSE 'shift|' END, {CommonColumns}, '|', [Amount]) AS [Value] FROM [JobTypeRates]");
        Assert.Equal(oldRows, rows.Order(StringComparer.Ordinal).ToList());

        var job = await db.JobTypes.AsNoTracking().Include(j => j.Rates).Include(j => j.ShiftRates).AsSplitQuery().SingleAsync(j => j.Id == jobType);
        Assert.Equal([(hourly, 30000m), (raised, 35000m)], job.Rates.OrderBy(r => r.EffectiveFrom).Select(r => (r.Id, r.HourlyRate)));
        Assert.Equal((shift, 300000m, new DateOnly(2026, 1, 1)), (job.ShiftRates.Single().Id, job.ShiftRates.Single().Amount, job.ShiftRates.Single().EffectiveFrom));
        Assert.Equal(2, await db.PayRates.CountAsync());
        Assert.Equal(1, await db.ShiftRates.CountAsync());
    }

    /// <summary>Each rate as text, with the kind and the amount the old tables give it.</summary>
    private static async Task<List<string>> OldRowsAsync(OmtsDbContext db)
    {
        var rows = await TextsAsync(db, $"SELECT CONCAT('hour|', {CommonColumns}, '|', [HourlyRate]) AS [Value] FROM [PayRates]");
        rows.AddRange(await TextsAsync(db, $"SELECT CONCAT('shift|', {CommonColumns}, '|', [Amount]) AS [Value] FROM [ShiftRates]"));
        return rows.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A row with only its required columns filled: its own foreign keys and checks are off, the rates only need the id to exist.</summary>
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
            "nvarchar" => "LEFT(CONVERT(nvarchar(36), NEWID()), 8)", // unique, for the name indexes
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
