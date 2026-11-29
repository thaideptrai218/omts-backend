using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Cultivation.Progress;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>The nursery batch a Seeding plan takes its seed from: the batch rules, what the open plans reserve, the options of a zone and the default of a session recorded from the plan.</summary>
public sealed class WorkDayPlanSourceBatchTests
{
    private static readonly Guid ZoneId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 9, 0, 0, TimeSpan.FromHours(7));

    private static SourceBatchFacts Facts(Guid? zone = null, int status = StatusIds.NurseryBatch.Completed, decimal left = 1000m, decimal reserved = 0m) =>
        new(zone ?? ZoneId, status, left, reserved);

    private static string? Code((string Code, string Text)? verdict) => verdict?.Code;

    // ---- The rules ----

    [Fact]
    public void A_ready_batch_of_the_zone_with_enough_left_is_accepted()
    {
        Assert.Null(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(), 400m));
    }

    [Fact]
    public void A_batch_of_another_zone_is_refused_before_anything_else()
    {
        var verdict = WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(zone: Guid.NewGuid(), status: StatusIds.NurseryBatch.Nursing, left: 0m), 0m);

        Assert.Equal(WorkDayPlanSeedingChecks.BatchOtherZone, Code(verdict));
    }

    [Theory]
    [InlineData(StatusIds.NurseryBatch.Nursing)]
    [InlineData(StatusIds.NurseryBatch.Cancelled)]
    public void A_batch_still_nursing_or_cancelled_is_not_ready(int status)
    {
        Assert.Equal(WorkDayPlanSeedingChecks.BatchNotReady, Code(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(status: status), 10m)));
    }

    [Fact]
    public void A_closed_batch_and_a_used_up_batch_are_empty()
    {
        Assert.Equal(WorkDayPlanSeedingChecks.BatchEmpty, Code(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(status: StatusIds.NurseryBatch.Closed, left: 0m), 10m)));
        Assert.Equal(WorkDayPlanSeedingChecks.BatchEmpty, Code(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(left: 0m), 10m)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_quantity_that_is_not_above_zero_is_short(int quantity)
    {
        Assert.Equal(WorkDayPlanSeedingChecks.BatchShort, Code(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(), quantity)));
    }

    [Fact]
    public void The_other_open_plans_reserve_their_pieces_and_only_the_rest_can_be_planned()
    {
        var facts = Facts(left: 1000m, reserved: 600m);

        Assert.Null(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", facts, 400m));
        var verdict = WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", facts, 400.5m);
        Assert.Equal(WorkDayPlanSeedingChecks.BatchShort, Code(verdict));
        Assert.Contains("400", verdict!.Value.Text);
    }

    [Fact]
    public void A_batch_reserved_beyond_what_is_left_has_nothing_available()
    {
        Assert.Equal(WorkDayPlanSeedingChecks.BatchShort, Code(WorkDayPlanSeedingChecks.BatchVerdict(ZoneId, "NU000001", Facts(left: 100m, reserved: 250m), 1m)));
    }

    // ---- The checks against the data ----

    private static readonly Product Oyster = new() { Name = "Hàu Thái Bình Dương" };
    private static readonly Product Rock = new() { Name = "Hàu đá" };

    private static NurseryBatch Batch(string code, int status = StatusIds.NurseryBatch.Completed, decimal survivors = 1000m, Guid? zone = null, Product? kind = null) => new()
    {
        Code = code, StatusId = status, Survivors = survivors, ZoneId = zone ?? ZoneId, QuantityIn = survivors, CompletedOn = new DateOnly(2026, 11, 20),
        SeedLotLine = new PurchaseReceiptLine { Item = new FarmingInputItem { ProductId = (kind ?? Oyster).Id, Product = kind ?? Oyster } },
    };

    private static WorkDayPlanSeedingChecks Checks(IReadOnlyList<NurseryBatch> batches, IReadOnlyDictionary<Guid, decimal> seeded, IReadOnlyDictionary<Guid, decimal> reserved, Action<Guid?>? onReserved = null)
    {
        var nurseries = StubProxy.Create<INurseryBatchRepository>(h =>
        {
            h["GetForEditAsync"] = a => batches.FirstOrDefault(b => b.Id == (Guid)a[0]!);
            h["CompletedAsync"] = _ => (IReadOnlyList<NurseryBatch>)batches.Where(b => b.StatusId == StatusIds.NurseryBatch.Completed).ToList();
            h["SeededByBatchAsync"] = _ => seeded;
        });
        var plans = StubProxy.Create<IWorkDayPlanRepository>(h => h["ReservedByBatchAsync"] = a =>
        {
            onReserved?.Invoke((Guid?)a[1]);
            return reserved;
        });
        var rafts = StubProxy.Create<IRaftRepository>(h => h["ListByZoneAsync"] = _ => (IReadOnlyList<Raft>)new List<Raft>());
        return new WorkDayPlanSeedingChecks(rafts, null!, null!, nurseries, plans, null!, new FixedTimeProvider(Now));
    }

    [Fact]
    public async Task The_source_batch_is_checked_against_the_pool_less_what_other_plans_reserved()
    {
        var batch = Batch("NU000001");
        var seeded = new Dictionary<Guid, decimal> { [batch.Id] = 300m };
        var reserved = new Dictionary<Guid, decimal> { [batch.Id] = 200m };
        var checks = Checks([batch], seeded, reserved);

        var (fits, fitsError) = await checks.SourceBatchAsync(ZoneId, batch.Id, 500m, null, default);
        var (_, shortError) = await checks.SourceBatchAsync(ZoneId, batch.Id, 501m, null, default);

        Assert.Same(batch, fits);
        Assert.Null(fitsError);
        Assert.Equal(ErrorKind.Conflict, shortError!.Kind);
        Assert.Equal(WorkDayPlanSeedingChecks.BatchShort, shortError.Details!["reasonCode"]);
    }

    [Fact]
    public async Task The_plan_being_changed_is_left_out_of_what_is_reserved()
    {
        var batch = Batch("NU000001");
        Guid? except = null;
        var planId = Guid.NewGuid();
        var checks = Checks([batch], new Dictionary<Guid, decimal>(), new Dictionary<Guid, decimal>(), e => except = e);

        await checks.SourceBatchAsync(ZoneId, batch.Id, 10m, planId, default);

        Assert.Equal(planId, except);
    }

    [Fact]
    public async Task An_unknown_source_batch_is_a_bad_field_and_another_zone_is_refused()
    {
        var other = Batch("NU000002", zone: Guid.NewGuid());
        var checks = Checks([other], new Dictionary<Guid, decimal>(), new Dictionary<Guid, decimal>());

        var (_, missing) = await checks.SourceBatchAsync(ZoneId, Guid.NewGuid(), 10m, null, default);
        var (_, wrongZone) = await checks.SourceBatchAsync(ZoneId, other.Id, 10m, null, default);

        Assert.Equal(ErrorKind.Validation, missing!.Kind);
        Assert.Equal(WorkDayPlanSeedingChecks.BatchOtherZone, wrongZone!.Details!["reasonCode"]);
    }

    [Fact]
    public async Task The_options_list_the_ready_batches_with_seed_left_and_what_is_reserved()
    {
        var open = Batch("NU000001", survivors: 1000m);
        var used = Batch("NU000002", survivors: 500m);
        var seeded = new Dictionary<Guid, decimal> { [open.Id] = 250m, [used.Id] = 500m };
        var reserved = new Dictionary<Guid, decimal> { [open.Id] = 900m };

        var options = await Checks([open, used], seeded, reserved).OptionsAsync(ZoneId, null, null, default);

        var row = Assert.Single(options.Batches);
        Assert.Equal((open.Id, "NU000001", new DateOnly(2026, 11, 20), 750m, 900m, 0m), (row.Id, row.Code, row.ReadyOn, row.PiecesLeft, row.ReservedByPlans, row.Available));
        Assert.True(options.HasSeedLots);
    }

    // ---- The open cycle of the raft: one kind of oyster ----

    private static WorkDayPlanSeedingChecks CycleChecks(CultivationCycle? cycle)
    {
        var query = StubProxy.Create<ICultivationCycleQuery>(h => h["OpenCycleAsync"] = _ => cycle is null ? null : new CycleSpan(cycle.Id, Guid.NewGuid(), new DateOnly(2026, 11, 1), null));
        var cycles = StubProxy.Create<ICultivationCycleRepository>(h => h["GetAsync"] = _ => cycle);
        return new WorkDayPlanSeedingChecks(null!, query, cycles, null!, null!, null!, new FixedTimeProvider(Now));
    }

    [Fact]
    public async Task A_raft_with_no_open_cycle_takes_a_batch_of_any_kind()
    {
        Assert.Null(await CycleChecks(null).KindRefusalAsync(new Raft { Code = "B1-02" }, Batch("NU000004", kind: Rock), default));
    }

    [Fact]
    public async Task A_raft_whose_open_cycle_farms_the_kind_takes_any_batch_of_it_and_refuses_another_kind_naming_both()
    {
        var checks = CycleChecks(new CultivationCycle { ProductId = Oyster.Id, Product = Oyster });
        var raft = new Raft { Code = "B1-02" };

        Assert.Null(await checks.KindRefusalAsync(raft, Batch("NU000003"), default));
        Assert.Null(await checks.KindRefusalAsync(raft, Batch("NU000005"), default));
        var refused = await checks.KindRefusalAsync(raft, Batch("NU000004", kind: Rock), default);
        Assert.Equal(ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(WorkDayPlanSeedingChecks.BatchOtherKind, refused.Details!["reasonCode"]);
        Assert.Contains("B1-02", refused.Message.Text);
        Assert.Contains("Hàu Thái Bình Dương", refused.Message.Text);
        Assert.Contains("Hàu đá", refused.Message.Text);
    }

    [Fact]
    public void A_cycle_with_no_kind_yet_takes_any_batch_and_a_batch_with_no_kind_fits_no_cycle_with_one()
    {
        Assert.Null(WorkDayPlanSeedingChecks.KindVerdict("B1-02", openCycle: true, null, null, "NU000004", Rock.Id, Rock.Name));
        var verdict = WorkDayPlanSeedingChecks.KindVerdict("B1-02", openCycle: true, Oyster.Id, Oyster.Name, "NU000004", null, null);
        Assert.Equal(WorkDayPlanSeedingChecks.BatchOtherKind, Code(verdict));
    }

    [Fact]
    public async Task The_options_name_the_kind_of_each_batch()
    {
        var open = Batch("NU000001");
        var other = Batch("NU000002", kind: Rock);
        var checks = Checks([open, other], new Dictionary<Guid, decimal>(), new Dictionary<Guid, decimal>());
        var options = await checks.OptionsAsync(ZoneId, null, null, default);

        Assert.Equal(
            new[] { (open.Id, Oyster.Id, Oyster.Name), (other.Id, Rock.Id, Rock.Name) }.OrderBy(x => x.Item1),
            options.Batches.Select(b => (b.Id, b.KindProductId!.Value, b.KindName!)).OrderBy(x => x.Item1));
    }

    // ---- Recording from the plan ----

    private static WorkDayPlan Plan(Guid? sourceBatch, decimal? expected) => new()
    {
        Code = "KNL000007", Kind = WorkDayPlanKind.Seeding, SourceNurseryBatchId = sourceBatch, ExpectedQuantity = expected, WorkDate = new DateOnly(2026, 11, 29),
        SourceNurseryBatch = sourceBatch is null ? null : new NurseryBatch { Code = "NU000001" },
    };

    [Fact]
    public void A_session_defaults_to_the_expected_quantity_of_the_plan_but_keeps_what_the_client_sent()
    {
        var plan = Plan(Guid.NewGuid(), 420m);

        Assert.Equal(420m, WorkDayPlanGateRules.SessionQuantity(plan, null));
        Assert.Equal(380.5m, WorkDayPlanGateRules.SessionQuantity(plan, 380.5m));
        Assert.Null(WorkDayPlanGateRules.SessionQuantity(null, null));
        Assert.Null(WorkDayPlanGateRules.SessionQuantity(Plan(null, null), null));
    }

    [Fact]
    public void A_seed_lot_other_than_the_one_of_the_plan_is_refused_in_vietnamese_with_a_plan_mismatch()
    {
        var plan = Plan(Guid.NewGuid(), 100m);
        var lot = Guid.NewGuid();

        Assert.Null(WorkDayPlanGateRules.LockedSeedLot(plan, lot, null));
        Assert.Null(WorkDayPlanGateRules.LockedSeedLot(plan, lot, lot));
        Assert.Null(WorkDayPlanGateRules.LockedSeedLot(plan, null, Guid.NewGuid()));
        var refused = WorkDayPlanGateRules.LockedSeedLot(plan, lot, Guid.NewGuid());
        Assert.Equal(ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, refused.Details!["reasonCode"]);
        Assert.Contains("KNL000007", refused.Message.Text);
    }

    [Fact]
    public void The_day_of_a_record_is_the_work_date_of_the_plan()
    {
        var plan = Plan(Guid.NewGuid(), 100m);
        var today = new DateOnly(2026, 11, 29);

        Assert.Equal((plan.WorkDate, (AppError?)null), WorkDayPlanGateRules.LockedDate(plan, null, today));
        Assert.Null(WorkDayPlanGateRules.LockedDate(plan, plan.WorkDate, today).Error);
        var other = WorkDayPlanGateRules.LockedDate(plan, plan.WorkDate.AddDays(-1), today).Error;
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, other!.Details!["reasonCode"]);
        Assert.Contains("29/11/2026", other.Message.Text);
    }

    [Fact]
    public void A_plan_of_a_day_that_has_not_come_cannot_be_recorded_yet()
    {
        var plan = Plan(Guid.NewGuid(), 100m);
        var refused = WorkDayPlanGateRules.LockedDate(plan, null, plan.WorkDate.AddDays(-1)).Error;

        Assert.Equal(WorkDayPlanGateRules.PlanNotRunning, refused!.Details!["reasonCode"]);
    }

    [Fact]
    public void The_person_in_charge_of_a_record_is_the_one_of_the_plan()
    {
        var plan = Plan(Guid.NewGuid(), 100m);
        plan.ResponsibleAccountId = Guid.NewGuid();

        Assert.Equal((plan.ResponsibleAccountId, (AppError?)null), WorkDayPlanGateRules.LockedResponsible(plan, null));
        Assert.Null(WorkDayPlanGateRules.LockedResponsible(plan, plan.ResponsibleAccountId).Error);
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, WorkDayPlanGateRules.LockedResponsible(plan, Guid.NewGuid()).Error!.Details!["reasonCode"]);
    }
}
