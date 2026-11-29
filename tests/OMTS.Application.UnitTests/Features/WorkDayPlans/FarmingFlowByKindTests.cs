using OMTS.Application.Common.Results;
using OMTS.Application.Features.Cultivation.Cycles;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Cultivation;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.WorkDayPlans;

/// <summary>
/// Farming flow by oyster kind: the action of a nursery plan, the seed lot a Start plan takes from, the completion by record, and the record fields locked to the plan.
/// </summary>
public sealed class FarmingFlowByKindTests
{
    private static string Reason(AppError? error) => (string)error!.Details!["reasonCode"]!;

    private static WorkDayPlan Nursery(NurseryPlanAction? action, Guid? batchId = null) => new()
    {
        Code = "KNL000011", Kind = WorkDayPlanKind.Nursery, NurseryAction = action, NurseryBatchId = batchId, WorkDate = new DateOnly(2026, 11, 29),
        NurseryBatch = batchId is null ? null : new NurseryBatch { Code = "NU000001" },
    };

    // ---- The action of a nursery plan (and the data move of older plans) ----

    [Fact]
    public void A_nursery_plan_made_before_the_action_existed_starts_a_batch_when_it_has_none_and_cares_for_one_when_it_has_one()
    {
        Assert.Equal(NurseryPlanAction.Start, WorkDayPlanRules.ActionOf(Nursery(null)));
        Assert.Equal(NurseryPlanAction.Care, WorkDayPlanRules.ActionOf(Nursery(null, Guid.NewGuid())));
    }

    [Fact]
    public void A_stored_action_wins_and_other_kinds_have_none()
    {
        Assert.Equal(NurseryPlanAction.Complete, WorkDayPlanRules.ActionOf(Nursery(NurseryPlanAction.Complete, Guid.NewGuid())));
        Assert.Equal(NurseryPlanAction.Start, WorkDayPlanRules.ActionOf(Nursery(NurseryPlanAction.Start)));
        Assert.Null(WorkDayPlanRules.ActionOf(new WorkDayPlan { Kind = WorkDayPlanKind.Seeding }));
        Assert.Null(WorkDayPlanRules.ActionOf(new WorkDayPlan { Kind = WorkDayPlanKind.Harvest }));
    }

    // ---- Completion gate ----

    [Fact]
    public void Only_the_care_of_a_nursery_batch_is_completed_by_hand()
    {
        Assert.Null(WorkDayPlanGateRules.ManualCompleteRefusal(Nursery(NurseryPlanAction.Care, Guid.NewGuid())));
        Assert.Null(WorkDayPlanGateRules.ManualCompleteRefusal(Nursery(null, Guid.NewGuid())));
        Assert.True(WorkDayPlanRules.AllowsManualComplete(Nursery(NurseryPlanAction.Care, Guid.NewGuid())));
    }

    [Theory]
    [InlineData(WorkDayPlanKind.Seeding, null)]
    [InlineData(WorkDayPlanKind.Harvest, null)]
    [InlineData(WorkDayPlanKind.Nursery, NurseryPlanAction.Start)]
    [InlineData(WorkDayPlanKind.Nursery, NurseryPlanAction.Complete)]
    public void Every_other_plan_is_refused_a_manual_complete_with_plan_record_required(WorkDayPlanKind kind, NurseryPlanAction? action)
    {
        var plan = new WorkDayPlan { Code = "KNL000012", Kind = kind, NurseryAction = action, NurseryBatchId = action == NurseryPlanAction.Complete ? Guid.NewGuid() : null, HarvestPlanLineId = kind == WorkDayPlanKind.Harvest ? Guid.NewGuid() : null };

        var refused = WorkDayPlanGateRules.ManualCompleteRefusal(plan);

        Assert.Equal(ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(WorkDayPlanGateRules.PlanRecordRequired, Reason(refused));
        Assert.Contains("KNL000012", refused.Message.Text);
        Assert.False(WorkDayPlanRules.AllowsManualComplete(plan));
    }

    // ---- Which plan a nursery record may come from ----

    [Fact]
    public void A_batch_is_started_only_from_a_start_plan()
    {
        var zone = Guid.NewGuid();
        var start = Nursery(NurseryPlanAction.Start);
        start.ZoneId = zone;
        start.Status = WorkDayPlanStatus.Ready;
        var care = Nursery(NurseryPlanAction.Care, Guid.NewGuid());
        care.ZoneId = zone;
        care.Status = WorkDayPlanStatus.Ready;

        Assert.Null(WorkDayPlanGateRules.ForRecord(start, WorkDayPlanKind.Nursery, zone, null, required: true, NurseryPlanAction.Start));
        var refused = WorkDayPlanGateRules.ForRecord(care, WorkDayPlanKind.Nursery, zone, null, required: true, NurseryPlanAction.Start);
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(refused));
        Assert.Contains("KNL000011", refused!.Message.Text);
    }

    [Fact]
    public void The_survivors_are_recorded_only_from_a_complete_plan_of_that_batch()
    {
        var zone = Guid.NewGuid();
        var batch = Guid.NewGuid();
        var complete = Nursery(NurseryPlanAction.Complete, batch);
        complete.ZoneId = zone;
        complete.Status = WorkDayPlanStatus.InProgress;
        var start = Nursery(NurseryPlanAction.Start);
        start.ZoneId = zone;
        start.Status = WorkDayPlanStatus.Ready;

        Assert.Null(WorkDayPlanGateRules.ForRecord(complete, WorkDayPlanKind.Nursery, zone, null, required: true, NurseryPlanAction.Complete));
        Assert.Null(WorkDayPlanGateRules.NurseryCompletionBatch(complete, batch, "NU000001"));
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.NurseryCompletionBatch(complete, Guid.NewGuid(), "NU000002")));
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.ForRecord(start, WorkDayPlanKind.Nursery, zone, null, required: true, NurseryPlanAction.Complete)));
    }

    // ---- Start plan: the seed lot in stock minus the other open Start plans ----

    private static readonly SourceSeedLotFacts Stock = new(OnHand: 1000m, Reserved: 300m);

    [Fact]
    public void A_start_plan_may_take_what_is_left_after_the_other_open_start_plans()
    {
        Assert.Null(WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", Stock, 700m));
        Assert.Null(WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", Stock, 1m));
    }

    [Fact]
    public void A_quantity_above_the_stock_left_is_short_and_the_sentence_gives_the_figures()
    {
        var verdict = WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", Stock, 701m)!.Value;

        Assert.Equal(WorkDayPlanNurseryChecks.SeedLotShort, verdict.Code);
        Assert.Contains("PN000123-1", verdict.Text);
        Assert.Contains("1000", verdict.Text);
        Assert.Contains("300", verdict.Text);
        Assert.Contains("700", verdict.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_quantity_of_nothing_is_short(int quantity)
    {
        Assert.Equal(WorkDayPlanNurseryChecks.SeedLotShort, WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", Stock, quantity)!.Value.Code);
    }

    [Fact]
    public void A_lot_with_nothing_on_hand_is_empty_before_the_quantity_is_asked()
    {
        Assert.Equal(WorkDayPlanNurseryChecks.SeedLotEmpty, WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", new SourceSeedLotFacts(0m, 0m), 10m)!.Value.Code);
        Assert.Equal(WorkDayPlanNurseryChecks.SeedLotEmpty, WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", new SourceSeedLotFacts(-2m, 0m), 10m)!.Value.Code);
    }

    [Fact]
    public void Plans_that_reserve_more_than_the_stock_leave_nothing_available()
    {
        Assert.Equal(WorkDayPlanNurseryChecks.SeedLotShort, WorkDayPlanNurseryChecks.Verdict("PN000123-1", "con", new SourceSeedLotFacts(100m, 150m), 1m)!.Value.Code);
    }

    // ---- Recording from a plan: the fields are the plan's ----

    [Fact]
    public void A_nursery_start_takes_the_seed_lot_of_the_plan_and_refuses_another()
    {
        var plan = Nursery(NurseryPlanAction.Start);
        var lot = Guid.NewGuid();

        Assert.Null(WorkDayPlanGateRules.LockedSeedLot(plan, lot, null));
        Assert.Null(WorkDayPlanGateRules.LockedSeedLot(plan, lot, lot));
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.LockedSeedLot(plan, lot, Guid.NewGuid())));
    }

    [Fact]
    public void A_record_made_before_the_work_date_is_not_running_and_one_on_another_day_is_a_mismatch()
    {
        var plan = Nursery(NurseryPlanAction.Complete, Guid.NewGuid());

        Assert.Equal(plan.WorkDate, WorkDayPlanGateRules.LockedDate(plan, null, plan.WorkDate).Date);
        Assert.Equal(WorkDayPlanGateRules.PlanNotRunning, Reason(WorkDayPlanGateRules.LockedDate(plan, null, plan.WorkDate.AddDays(-1)).Error));
        Assert.Equal(WorkDayPlanGateRules.PlanMismatch, Reason(WorkDayPlanGateRules.LockedDate(plan, plan.WorkDate.AddDays(1), plan.WorkDate.AddDays(2)).Error));
    }

    // ---- Cages above the plan line: a warning, never a refusal ----

    [Fact]
    public void Cages_above_the_line_warn_in_vietnamese_and_below_or_equal_do_not()
    {
        var line = new HarvestPlanLine { ExpectedCageCount = 10m };

        var warning = Assert.Single(HarvestPlanCages.Warnings(line, 12m));
        Assert.Equal(HarvestPlanCages.ExceededCode, warning.Code);
        Assert.Contains("lồng", warning.Message);
        Assert.Equal(10m, warning.Details!["expectedCages"]);
        Assert.Equal(12m, warning.Details["lotCages"]);
        Assert.Empty(HarvestPlanCages.Warnings(line, 10m));
        Assert.Empty(HarvestPlanCages.Warnings(line, 4m));
        Assert.Empty(HarvestPlanCages.Warnings(new HarvestPlanLine(), 99m));
        Assert.Empty(HarvestPlanCages.Warnings(null, 99m));
    }

    // ---- The kind of oyster of a cycle ----

    private static readonly Guid Oyster = Guid.NewGuid();
    private static readonly Guid Rock = Guid.NewGuid();

    [Fact]
    public void A_cycle_takes_a_batch_of_its_kind_and_refuses_another_with_both_kinds_named_in_vietnamese()
    {
        Assert.Null(WorkDayPlanSeedingChecks.KindVerdict("B01", true, Oyster, "Hàu sữa", "NU000001", Oyster, "Hàu sữa"));
        var verdict = WorkDayPlanSeedingChecks.KindVerdict("B01", true, Oyster, "Hàu sữa", "NU000002", Rock, "Hàu đá")!.Value;

        Assert.Equal(WorkDayPlanSeedingChecks.BatchOtherKind, verdict.Code);
        Assert.Contains("Hàu sữa", verdict.Text);
        Assert.Contains("Hàu đá", verdict.Text);
        Assert.Contains("NU000002", verdict.Text);
    }

    [Fact]
    public void A_raft_with_no_open_cycle_opens_one_of_the_kind_of_the_batch_so_any_batch_fits()
    {
        Assert.Null(WorkDayPlanSeedingChecks.KindVerdict("B01", false, null, null, "NU000002", Rock, "Hàu đá"));
    }

    [Fact]
    public void The_kind_of_a_batch_is_the_product_of_its_seed_item()
    {
        var batch = new NurseryBatch
        {
            Code = "NU000001",
            SeedLotLine = new PurchaseReceiptLine { Item = new FarmingInputItem { ProductId = Oyster, Product = new OMTS.Domain.Entities.Sales.Product { Name = "Hàu sữa" } } },
        };

        Assert.Equal((Oyster, "Hàu sữa"), WorkDayPlanSeedingChecks.KindOf(batch));
        Assert.Null(WorkDayPlanSeedingChecks.KindOf(new NurseryBatch { SeedLotLine = new PurchaseReceiptLine() }).Id);
    }

    [Fact]
    public void A_cycle_cannot_be_given_the_kind_of_a_seed_that_has_none()
    {
        Assert.False(CycleKindRules.Matches(Oyster, null));
        Assert.True(CycleKindRules.Matches(null, null));
    }

    [Fact]
    public void The_first_seeding_on_a_raft_without_a_cycle_opens_it_with_the_kind_of_the_batch_and_a_batch_without_a_kind_cannot()
    {
        var product = new OMTS.Domain.Entities.Sales.Product { Name = "Hàu sữa" };
        var withKind = new NurseryBatch { Code = "NU000001", SeedLotLine = new PurchaseReceiptLine { Item = new FarmingInputItem { ProductId = product.Id, Product = product } } };
        var withoutKind = new NurseryBatch { Code = "NU000002", SeedLotLine = new PurchaseReceiptLine { Item = new FarmingInputItem { Name = "Giống A" } } };

        var (kind, ok) = CultivationCycleService.ProductOfBatch(withKind);
        Assert.Same(product, kind);
        Assert.Null(ok);
        var (none, refused) = CultivationCycleService.ProductOfBatch(withoutKind);
        Assert.Null(none);
        Assert.Equal(CultivationCycleService.SeedItemWithoutProductReason, refused!.Details!["reasonCode"]);
    }
}
