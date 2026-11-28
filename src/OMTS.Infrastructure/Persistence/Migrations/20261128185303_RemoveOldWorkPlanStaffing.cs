using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OMTS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveOldWorkPlanStaffing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The old roster and line crews are dropped for good, so the people chosen on them move first. A deploy applies the migrations before any bootstrap step, so the move is done here, in SQL:
            // every open harvest plan (KHT) gets the work-day plan of each line that has none, its roster becomes the members of the plan of its first line, and the assignments of a line are linked to the
            // plan of the line. The statement does nothing when the old objects are gone already.
            migrationBuilder.Sql(
                "IF OBJECT_ID(N'HarvestPlanStaffMembers', N'U') IS NOT NULL AND COL_LENGTH(N'WorkAssignments', N'HarvestPlanLineId') IS NOT NULL AND COL_LENGTH(N'HarvestPlans', N'RequiredPeople') IS NOT NULL"
                + " EXEC(N'" + MoveOpenHarvestStaffingSql.Replace("'", "''") + "');");

            migrationBuilder.DropForeignKey(
                name: "FK_WorkAssignments_HarvestPlanLines_HarvestPlanLineId",
                table: "WorkAssignments");

            migrationBuilder.DropTable(
                name: "HarvestPlanStaffMembers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WorkDayPlan_Response",
                table: "WorkDayPlans");

            migrationBuilder.DropIndex(
                name: "IX_WorkAssignments_HarvestPlanLineId",
                table: "WorkAssignments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_HarvestPlan_RequiredPeople",
                table: "HarvestPlans");

            migrationBuilder.DropColumn(
                name: "Approved",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "RespondedAt",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "ResponseReason",
                table: "WorkDayPlans");

            migrationBuilder.DropColumn(
                name: "HarvestPlanLineId",
                table: "WorkAssignments");

            migrationBuilder.DropColumn(
                name: "RequiredPeople",
                table: "HarvestPlans");
        }

        // A plan is Ready when the confirmed members and the people hired outside reach the number needed, and Staffing when they do not; once it is full the invitations still waiting end as Unsuccessful.
        private const string SettleSql = @"
UPDATE w SET w.Status = CASE
    WHEN w.Status = N'Staffing' AND c.Present >= w.RequiredPeople THEN N'Ready'
    WHEN w.Status = N'Ready' AND c.Present < w.RequiredPeople THEN N'Staffing'
    ELSE w.Status END
FROM WorkDayPlans w
JOIN #Lines l ON l.PlanId = w.Id
CROSS APPLY (SELECT (SELECT COUNT(*) FROM WorkDayPlanMembers m WHERE m.PlanId = w.Id AND m.State IN (N'Accepted', N'ConfirmedOnBehalf'))
    + (SELECT ISNULL(SUM(h.People), 0) FROM PlanOutsiderHires h WHERE h.PlanId = w.Id) AS Present) c
WHERE w.Status IN (N'Staffing', N'Ready', N'InProgress');

UPDATE m SET m.State = N'Unsuccessful', m.RespondedAt = @now, m.UpdatedAt = @now
FROM WorkDayPlanMembers m
JOIN WorkDayPlans w ON w.Id = m.PlanId
JOIN #Lines l ON l.PlanId = w.Id
CROSS APPLY (SELECT (SELECT COUNT(*) FROM WorkDayPlanMembers x WHERE x.PlanId = w.Id AND x.State IN (N'Accepted', N'ConfirmedOnBehalf'))
    + (SELECT ISNULL(SUM(h.People), 0) FROM PlanOutsiderHires h WHERE h.PlanId = w.Id) AS Present) c
WHERE m.State = N'Invited' AND w.Status IN (N'Staffing', N'Ready', N'InProgress') AND c.Present >= w.RequiredPeople;
";

        // The open harvest plans are Draft 4201, Assigned 4202, Harvesting 4203, Received 4206 and HandedOver 4207; an account is Active at 301 and an access grant Effective at 501.
        private const string MoveOpenHarvestStaffingSql = @"
DECLARE @now datetimeoffset = SYSDATETIMEOFFSET();
DECLARE @moved nvarchar(500) = N'chuyển dữ liệu';

CREATE TABLE #Lines (
    LineId uniqueidentifier NOT NULL PRIMARY KEY, HarvestId uniqueidentifier NOT NULL, HarvestCode nvarchar(50) NOT NULL, LineNumber int NOT NULL, IsFirstLine bit NOT NULL,
    PlanId uniqueidentifier NOT NULL, IsNew bit NOT NULL, Unlinked int NOT NULL, LineDone bit NOT NULL DEFAULT 0, Code nvarchar(50) NULL);

INSERT INTO #Lines (LineId, HarvestId, HarvestCode, LineNumber, IsFirstLine, PlanId, IsNew, Unlinked)
SELECT l.Id, p.Id, p.Code, l.LineNumber,
    CASE WHEN l.LineNumber = MIN(l.LineNumber) OVER (PARTITION BY p.Id) THEN 1 ELSE 0 END,
    ISNULL(w.Id, NEWID()), CASE WHEN w.Id IS NULL THEN 1 ELSE 0 END,
    (SELECT COUNT(*) FROM WorkAssignments a WHERE a.HarvestPlanLineId = l.Id AND a.WorkDayPlanId IS NULL)
FROM HarvestPlanLines l
JOIN HarvestPlans p ON p.Id = l.PlanId
LEFT JOIN WorkDayPlans w ON w.HarvestPlanLineId = l.Id
WHERE p.StatusId IN (4201, 4202, 4203, 4206, 4207);

-- The codes come from the KNL sequence, in the order of the harvest plans and their lines; a number whose code is taken already is skipped, and the sequence moves on past the last number used.
DECLARE @new int = (SELECT COUNT(*) FROM #Lines WHERE IsNew = 1);
IF @new > 0
BEGIN
    DECLARE @last bigint = ISNULL((SELECT LastValue FROM DocumentSequences WHERE [Key] = N'KNL'), 0);
    CREATE TABLE #Free (N bigint NOT NULL, K int NOT NULL);
    WITH nums AS (
        SELECT TOP (@new + (SELECT COUNT(*) FROM WorkDayPlans)) @last + ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS N
        FROM sys.all_objects a CROSS JOIN sys.all_objects b)
    INSERT INTO #Free (N, K)
    SELECT N, ROW_NUMBER() OVER (ORDER BY N)
    FROM nums
    WHERE NOT EXISTS (SELECT 1 FROM WorkDayPlans w WHERE w.Code = N'KNL' + FORMAT(nums.N, N'000000'));

    UPDATE l SET l.Code = N'KNL' + FORMAT(f.N, N'000000')
    FROM #Lines l
    JOIN (SELECT LineId, ROW_NUMBER() OVER (ORDER BY HarvestCode, LineNumber) AS K FROM #Lines WHERE IsNew = 1) o ON o.LineId = l.LineId
    JOIN #Free f ON f.K = o.K;

    DECLARE @used bigint = (SELECT MAX(N) FROM #Free WHERE K <= @new);
    UPDATE DocumentSequences SET LastValue = @used WHERE [Key] = N'KNL';
    IF @@ROWCOUNT = 0 INSERT INTO DocumentSequences ([Key], LastValue) VALUES (N'KNL', @used);
END;

-- One plan per line without one. The person in charge is a Zone Manager of the zone when the Zone Managers harvest, otherwise an Owner (the one who made the harvest plan when it is one). The first line takes the number
-- of people the harvest plan needed (or the people confirmed on its roster, at least 1), every other line the people assigned to it, at least 1.
INSERT INTO WorkDayPlans (Id, Code, Kind, Status, WorkDate, StartsAt, ZoneId, RaftId, HarvestPlanLineId, CreatorAccountId, ResponsibleAccountId, RequiredPeople, ClientOperationId, CreatedAt)
SELECT l.PlanId, l.Code, N'Harvest', N'Staffing', p.PlannedDate, p.PlannedAt, r.ZoneId, ln.RaftId, l.LineId, p.CreatedByAccountId,
    COALESCE(
        CASE WHEN p.Executor = N'ZoneManager' THEN (
            SELECT TOP (1) a.Id FROM Accounts a
            WHERE a.SubjectType = N'Staff' AND a.StatusId = 301
              AND EXISTS (SELECT 1 FROM AccessGrants g JOIN Roles ro ON ro.Id = g.RoleId
                          WHERE g.AccountId = a.Id AND g.StatusId = 501 AND ro.Code = N'ZONE_MANAGER' AND (g.ZoneId IS NULL OR g.ZoneId = r.ZoneId))
            ORDER BY a.DisplayName, a.Id) END,
        (SELECT TOP (1) a.Id FROM Accounts a WHERE a.Id = p.CreatedByAccountId AND a.SubjectType = N'CooperativeOwner' AND a.StatusId = 301),
        (SELECT TOP (1) a.Id FROM Accounts a WHERE a.SubjectType = N'CooperativeOwner' AND a.StatusId = 301 ORDER BY a.CreatedAt, a.Id),
        p.CreatedByAccountId),
    CASE WHEN need.People < 1 THEN 1 WHEN need.People > 500 THEN 500 ELSE need.People END,
    NEWID(), @now
FROM #Lines l
JOIN HarvestPlanLines ln ON ln.Id = l.LineId
JOIN HarvestPlans p ON p.Id = l.HarvestId
JOIN Rafts r ON r.Id = ln.RaftId
CROSS APPLY (SELECT CASE WHEN l.IsFirstLine = 1
    THEN COALESCE(p.RequiredPeople, (SELECT CASE WHEN COUNT(*) < 1 THEN 1 ELSE COUNT(*) END FROM HarvestPlanStaffMembers s WHERE s.PlanId = p.Id AND s.State IN (N'Confirmed', N'ConfirmedManually', N'External')))
    ELSE l.Unlinked END AS People) need
WHERE l.IsNew = 1;

-- The roster of the harvest plan becomes the members of the plan of its first line. An invitation still waiting gets the usual 30 minutes to answer from now; a person hired on the spot is confirmed on behalf.
INSERT INTO WorkDayPlanMembers (Id, PlanId, EmployeeId, State, InvitedAt, Deadline, RespondedAt, Reason, AddedByAccountId, ConfirmedByAccountId, CreatedAt)
SELECT NEWID(), l.PlanId, s.EmployeeId,
    CASE s.State WHEN N'Invited' THEN N'Invited' WHEN N'Confirmed' THEN N'Accepted' WHEN N'Declined' THEN N'Declined' ELSE N'ConfirmedOnBehalf' END,
    s.InvitedAt,
    CASE WHEN s.State = N'Invited' THEN DATEADD(MINUTE, 30, @now) END,
    CASE WHEN s.State IN (N'Invited', N'Confirmed', N'ConfirmedManually', N'Declined') THEN s.RespondedAt ELSE COALESCE(s.RespondedAt, s.InvitedAt) END,
    CASE WHEN s.State IN (N'Invited', N'Confirmed') THEN NULL WHEN s.State = N'ConfirmedManually' THEN COALESCE(s.Reason, @moved) WHEN s.State = N'Declined' THEN s.Reason ELSE @moved END,
    s.AddedByAccountId,
    CASE WHEN s.State IN (N'Invited', N'Confirmed', N'Declined') THEN NULL ELSE COALESCE(s.ConfirmedByAccountId, s.AddedByAccountId, p.CreatedByAccountId) END,
    @now
FROM #Lines l
JOIN HarvestPlans p ON p.Id = l.HarvestId
JOIN HarvestPlanStaffMembers s ON s.PlanId = p.Id
WHERE l.IsNew = 1 AND l.IsFirstLine = 1;

-- The assignments of a line go to its plan. A person with no member on the plan yet becomes one, confirmed on behalf; a member still waiting or who declined is confirmed on behalf, the assignment being the proof.
SELECT a.Id AS AssignmentId, a.EmployeeId, a.CreatedAt, a.AssignedByAccountId, l.PlanId,
    ROW_NUMBER() OVER (PARTITION BY l.PlanId, a.EmployeeId ORDER BY a.CreatedAt, a.Id) AS Rn
INTO #A
FROM WorkAssignments a
JOIN #Lines l ON l.LineId = a.HarvestPlanLineId
WHERE a.WorkDayPlanId IS NULL;

UPDATE m SET
    m.State = CASE WHEN m.State IN (N'Invited', N'Declined') THEN N'ConfirmedOnBehalf' ELSE m.State END,
    m.Reason = CASE WHEN m.State IN (N'Invited', N'Declined') THEN @moved ELSE m.Reason END,
    m.ConfirmedByAccountId = CASE WHEN m.State IN (N'Invited', N'Declined') THEN x.AssignedByAccountId ELSE m.ConfirmedByAccountId END,
    m.RespondedAt = CASE WHEN m.State IN (N'Invited', N'Declined') THEN @now ELSE m.RespondedAt END,
    m.WorkAssignmentId = x.AssignmentId,
    m.UpdatedAt = @now
FROM WorkDayPlanMembers m
JOIN #A x ON x.PlanId = m.PlanId AND x.EmployeeId = m.EmployeeId AND x.Rn = 1;

INSERT INTO WorkDayPlanMembers (Id, PlanId, EmployeeId, State, InvitedAt, RespondedAt, Reason, AddedByAccountId, ConfirmedByAccountId, WorkAssignmentId, CreatedAt)
SELECT NEWID(), x.PlanId, x.EmployeeId, N'ConfirmedOnBehalf', x.CreatedAt, x.CreatedAt, @moved, x.AssignedByAccountId, x.AssignedByAccountId, x.AssignmentId, @now
FROM #A x
WHERE x.Rn = 1 AND NOT EXISTS (SELECT 1 FROM WorkDayPlanMembers m WHERE m.PlanId = x.PlanId AND m.EmployeeId = x.EmployeeId);

UPDATE a SET a.WorkDayPlanId = x.PlanId, a.UpdatedAt = @now
FROM WorkAssignments a
JOIN #A x ON x.AssignmentId = a.Id;

-- A line is done with its lot, or when it has lanes and every one of them is left out.
UPDATE l SET l.LineDone = CASE
    WHEN EXISTS (SELECT 1 FROM HarvestLots t WHERE t.HarvestPlanLineId = l.LineId) THEN 1
    WHEN c.Lanes > 0 AND c.Skipped >= c.Lanes THEN 1
    ELSE 0 END
FROM #Lines l
CROSS APPLY (SELECT COUNT(*) AS Lanes, COUNT(x.SkippedAt) AS Skipped FROM HarvestPlanLanes x WHERE x.LineId = l.LineId) c;
" + SettleSql + @"
-- The plan follows its line: Completed when the line is done, open again when the line is not done any more.
UPDATE w SET w.Status = N'Completed', w.CompletedAt = @now, w.UpdatedAt = @now
FROM WorkDayPlans w JOIN #Lines l ON l.PlanId = w.Id
WHERE l.LineDone = 1 AND w.Status IN (N'Staffing', N'Ready', N'InProgress');

UPDATE w SET w.Status = N'Staffing', w.CompletedAt = NULL, w.UpdatedAt = @now
FROM WorkDayPlans w JOIN #Lines l ON l.PlanId = w.Id
WHERE l.LineDone = 0 AND w.Status = N'Completed';
" + SettleSql + @"
-- Nothing may be left behind: the old objects are dropped next.
IF EXISTS (SELECT 1 FROM #Lines l WHERE NOT EXISTS (SELECT 1 FROM WorkDayPlans w WHERE w.HarvestPlanLineId = l.LineId))
   OR EXISTS (SELECT 1 FROM WorkAssignments a JOIN #Lines l ON l.LineId = a.HarvestPlanLineId WHERE a.WorkDayPlanId IS NULL)
    THROW 51000, 'Open harvest plans still have people that are not on work-day plans; the old roster and line crews are not dropped.', 1;
";

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Approved",
                table: "WorkDayPlans",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "RespondedAt",
                table: "WorkDayPlans",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResponseReason",
                table: "WorkDayPlans",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "HarvestPlanLineId",
                table: "WorkAssignments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RequiredPeople",
                table: "HarvestPlans",
                type: "int",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HarvestPlanStaffMembers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PlanId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AddedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConfirmedByAccountId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    InvitedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RespondedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    State = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HarvestPlanStaffMembers", x => x.Id);
                    table.CheckConstraint("CK_HarvestPlanStaffMember_ManualReason", "[State] <> 'ConfirmedManually' OR ([Reason] IS NOT NULL AND [ConfirmedByAccountId] IS NOT NULL)");
                    table.CheckConstraint("CK_HarvestPlanStaffMember_State", "[State] IN ('Invited', 'Confirmed', 'ConfirmedManually', 'Declined', 'External')");
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_Accounts_AddedByAccountId",
                        column: x => x.AddedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_Accounts_ConfirmedByAccountId",
                        column: x => x.ConfirmedByAccountId,
                        principalTable: "Accounts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_HarvestPlanStaffMembers_HarvestPlans_PlanId",
                        column: x => x.PlanId,
                        principalTable: "HarvestPlans",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_WorkDayPlan_Response",
                table: "WorkDayPlans",
                sql: "([Approved] IS NULL AND [RespondedAt] IS NULL) OR ([Approved] IS NOT NULL AND [RespondedAt] IS NOT NULL AND ([Approved] = 1 OR ([ResponseReason] IS NOT NULL AND LEN(LTRIM(RTRIM([ResponseReason]))) > 0)))");

            migrationBuilder.CreateIndex(
                name: "IX_WorkAssignments_HarvestPlanLineId",
                table: "WorkAssignments",
                column: "HarvestPlanLineId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_HarvestPlan_RequiredPeople",
                table: "HarvestPlans",
                sql: "[RequiredPeople] IS NULL OR [RequiredPeople] BETWEEN 1 AND 500");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_AddedByAccountId",
                table: "HarvestPlanStaffMembers",
                column: "AddedByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_ConfirmedByAccountId",
                table: "HarvestPlanStaffMembers",
                column: "ConfirmedByAccountId");

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_EmployeeId_State",
                table: "HarvestPlanStaffMembers",
                columns: new[] { "EmployeeId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_HarvestPlanStaffMembers_PlanId_EmployeeId",
                table: "HarvestPlanStaffMembers",
                columns: new[] { "PlanId", "EmployeeId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_WorkAssignments_HarvestPlanLines_HarvestPlanLineId",
                table: "WorkAssignments",
                column: "HarvestPlanLineId",
                principalTable: "HarvestPlanLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }
    }
}
