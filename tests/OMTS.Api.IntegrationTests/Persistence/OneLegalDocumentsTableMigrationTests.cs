using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Application.Features.Files;
using OMTS.Infrastructure.Persistence;
using OMTS.Infrastructure.Persistence.Queries;

namespace OMTS.Api.IntegrationTests.Persistence;

/// <summary>
/// The migration that puts the certifications of the cooperative and the licenses of the zones in one table. Every row keeps its id, its values, its file and its reminder markers on the way up and
/// on the way down, and a replaced license keeps the link to the newer one: the orphan file clean-up deletes the file of a row that went missing. Runs only with OMTS_TEST_SQLSERVER set.
/// </summary>
public class OneLegalDocumentsTableMigrationTests
{
    private const string SchemaQuery = """
        SELECT CONCAT('table ', t.name) AS [Value] FROM sys.tables t
        UNION ALL SELECT CONCAT('column ', t.name, ' ', c.name, ' ', TYPE_NAME(c.user_type_id), ' ', c.max_length, ' ', c.is_nullable) FROM sys.columns c JOIN sys.tables t ON t.object_id = c.object_id
        UNION ALL SELECT CONCAT('index ', OBJECT_NAME(i.object_id), ' ', i.name, ' ', i.is_unique, ' ', i.filter_definition) FROM sys.indexes i JOIN sys.tables t ON t.object_id = i.object_id WHERE i.type > 0
        UNION ALL SELECT CONCAT('fk ', f.name, ' ', f.delete_referential_action) FROM sys.foreign_keys f
        UNION ALL SELECT CONCAT('check ', c.name, ' ', c.definition) FROM sys.check_constraints c
        """;

    private const string CertificationColumns = "CONCAT([CooperativeId], '|', [Name], '|', [Number], '|', [Issuer], '|', [ExpiryDate], '|', [FileUrl], '|', CONVERT(nvarchar(40), [ExpiringReminderSentAt], 127), '|', CONVERT(nvarchar(40), [ExpiredReminderSentAt], 127), '|', CONVERT(nvarchar(40), [CreatedAt], 127), '|', [CreatedBy], '|', CONVERT(nvarchar(40), [UpdatedAt], 127), '|', [UpdatedBy])";

    [SqlServerFact]
    public async Task Up_down_and_up_again_keep_every_certification_and_license()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        var migrator = db.GetService<IMigrator>();
        var migrations = db.Database.GetMigrations().ToList();
        var own = migrations.Single(m => m.EndsWith("_OneLegalDocumentsTable", StringComparison.Ordinal));
        var previous = migrations[migrations.IndexOf(own) - 1];
        await migrator.MigrateAsync(previous);
        var oldSchema = await SchemaAsync(db);

        var cooperative = await InsertParentAsync(db, "Cooperatives");
        var zone = await InsertParentAsync(db, "FarmingZones");
        var (createdBy, updatedBy) = (Guid.NewGuid(), Guid.NewGuid());
        var (certification, bare, oldLicense, newLicense) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await ExecuteAsync(db, $"""
            INSERT INTO [CooperativeCertifications] ([Id], [CooperativeId], [Name], [Number], [Issuer], [ExpiryDate], [FileUrl], [ExpiringReminderSentAt], [ExpiredReminderSentAt], [CreatedAt], [CreatedBy], [UpdatedAt], [UpdatedBy])
            VALUES ('{certification}', '{cooperative}', N'VietGAP hàu', N'VG-01', N'Sở NN', '2027-03-04', N'cooperative-certifications/a.pdf', '2027-02-01T07:00:00+07:00', '2027-03-05T07:00:00+07:00', '2026-01-02T03:04:05+07:00', '{createdBy}', '2026-02-03T04:05:06+07:00', '{updatedBy}');
            INSERT INTO [CooperativeCertifications] ([Id], [CooperativeId], [Name], [CreatedAt]) VALUES ('{bare}', '{cooperative}', N'Chứng nhận trống', SYSDATETIMEOFFSET());
            INSERT INTO [ZoneComplianceDocuments] ([Id], [ZoneId], [DocumentNumber], [DocumentType], [Holder], [IssuingAuthority], [LegalScope], [EffectiveDate], [ExpiryDate], [EvidenceFileUrl], [ExpiringReminderSentAt], [CreatedAt], [CreatedBy])
            VALUES ('{oldLicense}', '{zone}', N'GP-1', N'AQUACULTURE_LICENSE', N'HTX', N'UBND tỉnh', N'Nuôi hàu', '2025-01-01', '2026-01-01', N'zone-licenses/old.pdf', '2025-12-01T07:00:00+07:00', '2025-01-02T03:04:05+07:00', '{createdBy}');
            INSERT INTO [ZoneComplianceDocuments] ([Id], [ZoneId], [DocumentNumber], [ExpiryDate], [EvidenceFileUrl], [ReplacesDocumentId], [CreatedAt])
            VALUES ('{newLicense}', '{zone}', N'GP-2', '2030-01-01', N'zone-licenses/new.pdf', '{oldLicense}', SYSDATETIMEOFFSET());
            """);
        var oldRows = await OldRowsAsync(db);

        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        var upSchema = await SchemaAsync(db);
        await AssertUpAsync(db, cooperative, zone, certification, bare, oldLicense, newLicense, oldRows);

        await migrator.MigrateAsync(previous);
        Assert.Equal(oldSchema, await SchemaAsync(db));
        Assert.Equal(oldRows, await OldRowsAsync(db));

        await migrator.MigrateAsync();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Equal(upSchema, await SchemaAsync(db));
        await AssertUpAsync(db, cooperative, zone, certification, bare, oldLicense, newLicense, oldRows);
    }

    /// <summary>The database refuses a paper without its owner, with both owners, with the columns of the other kind, of an unknown kind, or a certification in a replace link.</summary>
    [SqlServerFact]
    public async Task The_table_takes_one_owner_of_the_kind_and_the_columns_of_the_kind()
    {
        await using var database = SqlServerTestDatabase.Create();
        await using var db = database.CreateContext();
        await db.Database.MigrateAsync();
        var cooperative = await InsertParentAsync(db, "Cooperatives");
        var zone = await InsertParentAsync(db, "FarmingZones");
        var license = Guid.NewGuid();

        await ExecuteAsync(db, Insert("Cooperative", $"[CooperativeId]='{cooperative}'", "[Name]=N'Chứng nhận'"));
        await ExecuteAsync(db, Insert("Zone", $"[ZoneId]='{zone}'", "[Number]=N'GP-1'", $"[Id]='{license}'"));

        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Cooperative", "[Name]=N'x'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Cooperative", $"[CooperativeId]='{cooperative}'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Cooperative", $"[CooperativeId]='{cooperative}'", "[Name]=N'x'", $"[ZoneId]='{zone}'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Cooperative", $"[CooperativeId]='{cooperative}'", "[Name]=N'x'", "[Holder]=N'HTX'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Cooperative", $"[CooperativeId]='{cooperative}'", "[Name]=N'x'", $"[ReplacesDocumentId]='{license}'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Zone", $"[ZoneId]='{zone}'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Zone", $"[ZoneId]='{zone}'", "[Number]=N'GP-2'", "[Name]=N'x'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Zone", $"[ZoneId]='{zone}'", "[Number]=N'GP-2'", $"[CooperativeId]='{cooperative}'"));
        await RefusedAsync(db, "CK_LegalDocuments_Owner", Insert("Other", $"[ZoneId]='{zone}'", "[Number]=N'GP-2'"));
        await RefusedAsync(db, "FK_LegalDocuments_FarmingZones_ZoneId", Insert("Zone", $"[ZoneId]='{Guid.NewGuid()}'", "[Number]=N'GP-2'"));
        await RefusedAsync(db, "FK_LegalDocuments_Cooperatives_CooperativeId", Insert("Cooperative", $"[CooperativeId]='{Guid.NewGuid()}'", "[Name]=N'x'"));

        // A license is replaced at most once.
        await ExecuteAsync(db, Insert("Zone", $"[ZoneId]='{zone}'", "[Number]=N'GP-2'", $"[ReplacesDocumentId]='{license}'"));
        await RefusedAsync(db, "IX_LegalDocuments_ReplacesDocumentId", Insert("Zone", $"[ZoneId]='{zone}'", "[Number]=N'GP-3'", $"[ReplacesDocumentId]='{license}'"));
    }

    private static async Task AssertUpAsync(OmtsDbContext db, Guid cooperative, Guid zone, Guid certification, Guid bare, Guid oldLicense, Guid newLicense, List<string> oldRows)
    {
        db.ChangeTracker.Clear();
        Assert.Equal(4, await ScalarAsync(db, "SELECT COUNT(*) AS [Value] FROM [LegalDocuments]"));
        Assert.Equal(2, await db.CooperativeCertifications.CountAsync());
        Assert.Equal(2, await db.ZoneComplianceDocuments.CountAsync());

        // The certifications read back as saved, with the same text the old table gave.
        var certifications = await TextsAsync(db, $"SELECT CONCAT('cert|', [Id], '|', {CertificationColumns}) AS [Value] FROM [LegalDocuments] WHERE [OwnerType] = N'Cooperative'");
        Assert.Equal(oldRows.Where(r => r.StartsWith("cert|", StringComparison.Ordinal)).Order(StringComparer.Ordinal), certifications.Order(StringComparer.Ordinal));

        var saved = await db.CooperativeCertifications.AsNoTracking().SingleAsync(c => c.Id == certification);
        Assert.Equal((cooperative, "VietGAP hàu", "VG-01", "Sở NN", new DateOnly(2027, 3, 4), "cooperative-certifications/a.pdf"), (saved.CooperativeId, saved.Name, saved.Number, saved.Issuer, saved.ExpiryDate, saved.FileUrl));
        Assert.Null((await db.CooperativeCertifications.AsNoTracking().SingleAsync(c => c.Id == bare)).Number);

        var old = await db.ZoneComplianceDocuments.AsNoTracking().SingleAsync(d => d.Id == oldLicense);
        Assert.Equal((zone, "GP-1", "AQUACULTURE_LICENSE", "HTX", "UBND tỉnh", "Nuôi hàu", new DateOnly(2025, 1, 1), "zone-licenses/old.pdf"),
            (old.ZoneId, old.DocumentNumber, old.DocumentType, old.Holder, old.IssuingAuthority, old.LegalScope, old.EffectiveDate, old.EvidenceFileUrl));
        Assert.Equal(DateTimeOffset.Parse("2025-12-01T07:00:00+07:00"), old.ExpiringReminderSentAt);
        var replacing = await db.ZoneComplianceDocuments.AsNoTracking().SingleAsync(d => d.ReplacesDocumentId == oldLicense);
        Assert.Equal((newLicense, (string?)null), (replacing.Id, replacing.DocumentType));

        // The clean-up reads each kind apart: a kind that read the other's files, or none, would delete files in use.
        var references = new StoredFileReferenceQuery(db);
        Assert.Equal(["cooperative-certifications/a.pdf"], await references.ReferencedKeysAsync(FileCategories.CooperativeCertifications, default));
        Assert.Equal(["zone-licenses/new.pdf", "zone-licenses/old.pdf"], (await references.ReferencedKeysAsync(FileCategories.ZoneLicenses, default)).Order(StringComparer.Ordinal));
    }

    private static string Insert(string ownerType, params string[] values)
    {
        var pairs = values.Select(v => v.Split('=', 2)).ToList();
        var id = pairs.Any(p => p[0] == "[Id]") ? "" : ", [Id]";
        var idValue = id.Length == 0 ? "" : ", NEWID()";
        return $"INSERT INTO [LegalDocuments] ([OwnerType], [CreatedAt]{id}{string.Concat(pairs.Select(p => ", " + p[0]))}) VALUES (N'{ownerType}', SYSDATETIMEOFFSET(){idValue}{string.Concat(pairs.Select(p => ", " + p[1]))})";
    }

    private static async Task RefusedAsync(OmtsDbContext db, string rule, string sql) =>
        Assert.Contains(rule, (await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => ExecuteAsync(db, sql))).Message);

    /// <summary>Each old row as text, with the columns the old tables have.</summary>
    private static async Task<List<string>> OldRowsAsync(OmtsDbContext db)
    {
        var rows = await TextsAsync(db, $"SELECT CONCAT('cert|', [Id], '|', {CertificationColumns}) AS [Value] FROM [CooperativeCertifications]");
        rows.AddRange(await TextsAsync(db, """
            SELECT CONCAT('zone|', [Id], '|', [ZoneId], '|', [DocumentNumber], '|', [DocumentType], '|', [Holder], '|', [IssuingAuthority], '|', [LegalScope], '|', [EffectiveDate], '|', [ExpiryDate], '|', [EvidenceFileUrl], '|', [ReplacesDocumentId],
                '|', CONVERT(nvarchar(40), [ExpiringReminderSentAt], 127), '|', CONVERT(nvarchar(40), [ExpiredReminderSentAt], 127), '|', CONVERT(nvarchar(40), [CreatedAt], 127), '|', [CreatedBy]) AS [Value] FROM [ZoneComplianceDocuments]
            """));
        return rows.Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>A row with only its required columns filled: its own foreign keys and checks are off, the papers only need the id to exist.</summary>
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
