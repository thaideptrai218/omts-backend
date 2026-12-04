# Code review: 4 table merges (G1 lane materials, G3 record employees, G4 job type rates, G5 categories)

Read-only. No shell ran in this session (Bash was refused by the environment), so there was no `git diff` or `git status`. The changed files were found by symbol grep, and the "before" code was read in a sibling worktree that still has develop's version (G1's old `LaneIncidentService` came from `omts-backend-record-employees`). Nothing was built or executed. Every finding comes from reading the code.

## Verdict per branch

| Branch | Verdict |
|---|---|
| G1 lane-materials | **1 likely bug (High)** + 2 behaviour changes for the owner to decide (Medium) |
| G3 record-employees | No issues found |
| G4 job-type-rates | 1 deviation from the accepted lock pattern (Medium, risk not verified) |
| G5 categories | Same lock deviation (Low/Medium, risk not verified). Cross-kind lookups OK |

---

## High

### H1. G1: repair and restore responses list each material twice
- `src/OMTS.Application/Features/Farming/Rafts/LaneIncidentService.cs:324` `usages.Add(usage)`, then `:326` `incident.Materials.Add(usage)`.
- The incident is already tracked (`incidents.Add(incident)` at `:173` and `:377`), and `usage.LaneIncidentId = incident.Id` is set at `:317`. When `db.MaterialUsages.Add(usage)` starts tracking the usage (`MaterialUsageRepository.cs:21`), EF's initial navigation fixup finds the tracked principal and puts the usage into `incident.Materials`. EF checks `Contains` before it adds. Line 326 is a plain `List<T>.Add` (`LaneIncident.Materials = []`, `LaneIncident.cs:51`), which does not dedupe, so the usage ends up in the list twice.
- The old code was safe because it ran in the other order: collection add, then DbSet add (old lines 325-327). G3's `RecordCrewService.Apply` uses the same safe order.
- Effect: the DB is correct, since EF inserts each entity once. `SavedAsync` (`:428-434`) builds the response from the in-memory `incident` through `views.ViewAsync(incident)`, so `incident.materials` in the POST repair and POST restore responses contains each line twice. A history GET re-reads from the DB and is correct.
- The tests would fail if this reading is right: `tests/OMTS.Api.IntegrationTests/Farming/LaneIncidentTests.cs:151`, `:171` and `:486` call `Assert.Single(...materials...)`. These API integration tests are not in the verified list. Run `LaneIncidentTests` to confirm.
- Supporting evidence: the photo path in the same service already uses the safe order, collection first and then DbSet (`:116-117`, `incident.Photos.Add(photo); incidents.AddPhoto(photo);`).
- Fix: delete line 326, because fixup already does it. Or swap the order back: `incident.Materials.Add(usage)` first, then `usages.Add(usage)`.

## Medium

### M1. G1: removing a usage from a lane repair now succeeds and silently drops the line from lane history
- `src/OMTS.Application/Features/Cultivation/MaterialUsages/MaterialUsageRemoveService.cs:68` `usages.Remove(usage)`.
- Before: `LaneIncidentMaterials.MaterialUsageId` had a NoAction FK. The DELETE raised 547 "REFERENCE", which `UnitOfWork.cs:31` does not map. The result was an unhandled `DbUpdateException`; I did not read the exception middleware, but it was most likely a 500.
- Now: the usage is on the dependent side (`MaterialUsages.LaneIncidentId`), so the delete commits. The repair entry in lane history loses the material. Only the audit log keeps it.
- No code outside `LaneIncidentService.cs:317` reads `LaneIncidentId`, so nothing guards lane-linked usages.
- Owner decision. Either accept it (and document it), or refuse with 409 when `usage.LaneIncidentId != null`, with a reasonCode such as `USAGE_FROM_LANE_REPAIR`.

### M2. G1: editing a lane-linked usage can move it to another raft, and lane history then shows another raft's usage
- `MaterialUsageEditService.cs:55` (target raft from the request) and `:100-101` (RaftId, date, item and quantity are overwritten). `LaneIncidentId` is kept.
- Scenario: a repair on raft A lane 3 posts usage U. A Zone Manager edits U to raft B. Raft A's lane history (`LaneIncidentRepository.ListOfRaftAsync:13-17`, filtered by the incident's raft, Include Materials) still lists U, while U now counts in raft B's materials.
- Before, the copy kept the old figures, so it was stale but tied to raft A. Changes to item and quantity are the intended "history reads the usage". A change of raft is not covered by that.
- Owner decision. Either refuse a raft change when `LaneIncidentId != null`, or clear `LaneIncidentId` on a raft move.

### M3. G4 (and G5): the lock statement differs from the accepted pattern, and the TOP (0) form may take no lock
- G4 `20261204225300_OneJobTypeRatesTable.cs:19-22` and `:134`. G5 `20261204230609_OneCategoriesTable.cs:20-23` and `:127`. Both use `SELECT TOP (0) 1 FROM [T] WITH (TABLOCKX, HOLDLOCK)`.
- The accepted migrations (#210 `OneLegalDocumentsTable.cs:17-22` and `OnePhotosTable.cs:20-30`) use `IF EXISTS (SELECT 1 FROM [T] WITH (TABLOCKX, HOLDLOCK)) SET @locked = 1;`. That form has to open the table.
- Not verified: whether SQL Server simplifies `TOP (0)` to a Constant Scan and never takes the table lock. Sources disagree and I could not run anything. No migration test checks locks: there is no `dm_tran_locks` and no concurrent-insert test.
- Why it matters for G4: `deploy.sh` runs `seed --bootstrap` (the migrations) while the old API is still serving (`docs/operations-reference.md:221-222`). Up never runs DDL on `PayRates` before `DropTable` (`:90`). If the lock is not held, an hourly rate the old API commits between the `INSERT…SELECT` (`:84-88`) and `DropTable` is lost without any error, and that rate feeds payroll. The window is milliseconds, but nothing reports the loss.
- G5 is less exposed. An item saved in that window that points at a lost group makes `AddForeignKey FK_FarmingInputItems_Categories_ItemGroupId` (`:107`) fail, and the migration rolls back. A lost group that no item uses is still lost silently. `ProductCategories` gets Sch-M from the first FK drop and rename anyway.
- Fix (cheap, no behaviour change): use the `IF EXISTS` form from #210 in both Up and Down of G4 and G5. Or check it in SSMS: `BEGIN TRAN; SELECT TOP (0) 1 FROM PayRates WITH (TABLOCKX, HOLDLOCK); SELECT resource_type, request_mode FROM sys.dm_tran_locks WHERE request_session_id=@@SPID; ROLLBACK;`. If there is no `OBJECT X` row, the lock is not taken.

## Low / informational

- **G1 Up data effect:** for existing repairs, lane history now shows the usage's current item, quantity and issue instead of the copy. Where a usage was edited after the repair, the old copy's figures are discarded without a trace. This is intended per the migration summary. Mention it in release notes.
- **Merging all four:** each branch adds a migration, changes `OmtsDbContextModelSnapshot.cs`, and edits the same paragraph of `docs/operations-reference.md` (~l.233-237). Expect conflicts. After merging all four into develop, rerun `has-pending-model-changes` and the fresh-DB SQL test on the merged branch. The migrations do not touch each other's tables (G1 MaterialUsages, G3 crew tables, G4 rates, G5 groups and the FarmingInputItems FK). Their order is G1 < G4 < G3 < G5 by timestamp, and it does not matter.
- **G3:** the clustered PK is now a random `NEWID()`/`Guid.NewGuid()`, where it used to be clustered on (record, employee). Crew reads now seek on the filtered unique index plus a key lookup. Negligible at this size.
- **G4/G5:** copied PayRates and InputItemGroups rows get a new RowVersion. A client holding an old version gets a 409 once. This is documented.

## Checked and found OK

- **G1:** `LaneIncidentViews` only reads `ItemId`, `Quantity` and `IssueId`, which all exist on MaterialUsage, and the view DTO is unchanged. The new FK is on the dependent side, so no incident delete path exists to be blocked (I found no `LaneIncidents.Remove` or `ExecuteDelete`). Up stops with THROW when a usage is linked to two incidents. Down rebuilds from the usage rows before dropping the FK and column. Insert order (incident before usage) is handled by EF.
- **G3:** `RecordCrewService.Apply` calls `links.Add` and then `store.Add`, so rows are explicitly Added and there is no Modified/UPDATE trap from the client-set Guid key, and no duplicate in the collection. Removes only touch loaded rows (with Id). `HarvestLotRepository.cs:238` and `SeedingRecordRepository.cs:61` use loaded `Crew` (Included via `WithAll`/`WithLot`), the same as before. No code relies on the composite key (no Find, Attach or key equality). `UnitOfWork` maps 2601/2627 by number, so the switch from a PK violation (2627) to a filtered unique index violation (2601) is still a `DuplicateRecordException`. No raw SQL in src uses the old table names. The typed DbSets (`db.HarvestRecordEmployees` etc.) filter by discriminator. Up takes each TABLOCKX inside the reading `INSERT…SELECT` and holds it to commit.
- **G4:** every read goes through `JobType.Rates` (PayRate) or `JobType.ShiftRates` (ShiftRate) navigations, or through the typed `db.PayRates`/`db.ShiftRates`, so the discriminator always applies, including the sort subqueries at `LaborSettingsRepositories.cs:53-57`. The same-date lookups (`PayRateService:59`, `ShiftRateService:58`) match the per-kind unique index. No raw SQL or index-name references in src. The CHECK `[Amount] IS NOT NULL AND [Amount] > 0` covers the nullable shared column.
- **G5:** every validation path uses the typed repositories (Set<ProductCategory> or Set<InputItemCategory>):
  - product CategoryId: `ProductService.cs:425`
  - item ItemGroupId: `FarmingInputItemService.cs:478`
  - ParentId: `ProductCategoryService.cs:48,107` and `InputCatalogueServices.cs:190,252`, through `ParentError` over the typed `ListAsync`
  - imports: name to id through the typed `ListAsync` (`ProductFileService.cs:104`, `FarmingInputItemFileService.cs:118`)
  - reports: `EndOfDayReportQuery:315` and `ProductStockReportQuery:60` use `db.ProductCategories`

  A wrong-kind id is therefore refused as "not found". In Down, the single-statement `INSERT…SELECT` into the new `InputItemGroups` has its own live self-FK (`:158-163`). SQL Server checks the FK per statement, so a parent and its child go in together, and the verified round-trip test seeds exactly that case (`OneCategoriesTableMigrationTests.cs:42-43`). Down would fail closed, with no data loss, only if cross-kind ParentIds existed: deleting the InputItem rows would then leave a ProductCategory parent missing, and re-adding `FK_ProductCategories_ProductCategories_ParentId` would fail. The app cannot create such rows.

## Unresolved questions
1. Is H1 real? It needs a run of `LaneIncidentTests` (repair and restore). I am confident from EF's fixup semantics, but did not execute it.
2. Does `SELECT TOP (0) … WITH (TABLOCKX, HOLDLOCK)` take the X table lock on SQL Server 2022 Express? A one-line `dm_tran_locks` check settles it. Switching to the `IF EXISTS` form makes the question moot.
3. G1 M1/M2: should usages that came from a lane repair be removable or movable to another raft? Product owner to decide.

**Status:** DONE_WITH_CONCERNS
**Summary:** G3 has no issues. G1 has a likely duplicate-materials bug in the repair and restore responses (the add order changed in `PostMaterialsAsync`) plus two behaviour changes for the owner to decide. G4 and G5 use a `SELECT TOP (0)` lock statement instead of the accepted `IF EXISTS` form, and it may take no lock.
**Concerns/Blockers:** Nothing was executed (no shell, and no build or test by request). H1 needs `LaneIncidentTests` run. The TOP (0) lock behaviour needs one `dm_tran_locks` check, or a switch to the `IF EXISTS` form.
