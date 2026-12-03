using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Harvest;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Application.UnitTests.Features.Sales;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;
using ProductLineService = OMTS.Application.Features.Harvest.HarvestLotProductLineService;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>The weighing sheets of a lot (decision of 03/12/2026): the sheets a new lot gets, the lot's kg as the sum of its completed sheets with the ledger moving by the difference, the order of a sheet changing, and who moves a cage.</summary>
public sealed class HarvestLotSheetTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 3, 9, 0, 0, TimeSpan.FromHours(7));
    private readonly InMemoryProductStock stock = new();
    private readonly Guid milky = Guid.NewGuid();

    private static SalesOrder Order(string code, int statusId = StatusIds.SalesOrder.Draft, Guid? account = null) =>
        new() { Code = code, StatusId = statusId, Customer = account is null ? null : new Customer { Name = $"Khách {code}", AccountId = account } };

    // ---- The sheets of a new lot ----

    [Fact]
    public void A_lot_outside_a_plan_gets_one_sheet_without_an_order()
    {
        var lot = new HarvestLot { LotCode = "TH-1" };

        var sheet = Assert.Single(LotSheetFactory.ForNewLot(lot, []));

        Assert.Equal(("TH-1-P1", 1, null), (sheet.Code, sheet.Number, sheet.SalesOrderId));
        Assert.Same(sheet, Assert.Single(lot.Sheets));
    }

    [Fact]
    public void A_lot_of_a_plan_with_orders_gets_one_sheet_per_order_by_order_code_and_skips_a_cancelled_one()
    {
        var lot = new HarvestLot { LotCode = "TH-1" };
        SalesOrder second = Order("DH000002"), first = Order("DH000001"), cancelled = Order("DH000000", StatusIds.SalesOrder.Cancelled);

        var sheets = LotSheetFactory.ForNewLot(lot, [second, cancelled, first]);

        Assert.Equal([("TH-1-P1", first.Id), ("TH-1-P2", second.Id)], sheets.Select(s => (s.Code, (Guid)s.SalesOrderId!)));
    }

    [Fact]
    public void A_lot_of_a_plan_whose_orders_are_all_cancelled_gets_the_sheet_without_an_order()
    {
        var lot = new HarvestLot { LotCode = "TH-1" };

        var sheet = Assert.Single(LotSheetFactory.ForNewLot(lot, [Order("DH000001", StatusIds.SalesOrder.Cancelled)]));

        Assert.Null(sheet.SalesOrderId);
    }

    [Fact]
    public void The_next_sheet_of_a_lot_takes_the_number_after_its_highest()
    {
        var lot = new HarvestLot { LotCode = "TH-1" };
        LotSheetFactory.ForNewLot(lot, [Order("DH000001"), Order("DH000002")]);

        Assert.Equal("TH-1-P3", LotSheetFactory.Next(lot, null).Code);
    }

    [Fact]
    public void The_agreement_of_a_sheet_holds_only_for_the_weighing_it_was_given_to()
    {
        var sheet = new HarvestLotWeighingSheet { WeighedKg = 80m, WeighedAt = At, WeighingAgreedAt = At, WeighingAgreedKg = 80m, WeighingAgreedFor = At };
        Assert.True(sheet.IsWeighingAgreed);

        sheet.WeighedAt = At.AddMinutes(5);
        Assert.False(sheet.IsWeighingAgreed);
    }

    // ---- The kg of the lot and the ledger ----

    private ProductLineService Lines() => new(
        StubProxy.Create<IProductRepository>(_ => { }), StubProxy.Create<IHarvestLotRepository>(_ => { }), StubProxy.Create<IHarvestLotSalesQuery>(_ => { }), stock,
        new Application.Features.Sales.Products.ProductStockLedger(stock, new Fakes.FakeCurrentUser(Guid.NewGuid()), new Fakes.FixedTimeProvider(At)));

    private HarvestLot LotOfTwoSheets(out HarvestLotWeighingSheet first, out HarvestLotWeighingSheet second)
    {
        var lot = new HarvestLot
        {
            LotCode = "TH-1", HarvestedAt = At, Raft = new Domain.Entities.Farming.Raft { Code = "B01" },
            ProductLines = [new HarvestLotProductLine { LineNumber = 1, ProductId = milky, CageCount = 4, Kg = 200m }],
        };
        first = LotSheetFactory.Next(lot, null);
        second = LotSheetFactory.Next(lot, null);
        return lot;
    }

    /// <summary>Completes a sheet as the weighing service does: the sheet's kg, the ledger, then the lot's figures.</summary>
    private async Task CompleteAsync(HarvestLot lot, HarvestLotWeighingSheet sheet, decimal kg, DateTimeOffset at)
    {
        (sheet.WeighedKg, sheet.WeighedAt) = (kg, at);
        await Lines().WeighAsync(lot, "B01", LotWeighingTotals.KgByLine(lot), CancellationToken.None);
        LotWeighingTotals.Apply(lot);
    }

    private decimal OnHand(HarvestLot lot) => stock.Rows.Where(r => r.HarvestLotId == lot.Id).Sum(r => r.QuantityKg);

    [Fact]
    public async Task The_kg_of_the_lot_are_the_sum_of_its_completed_sheets_and_the_ledger_follows_in_any_order()
    {
        var lot = LotOfTwoSheets(out var first, out var second);
        Assert.Null(LotWeighingTotals.KgOf(lot));

        await CompleteAsync(lot, second, 40m, At.AddMinutes(10));
        Assert.Equal((40m, 40m), (lot.WeighedKg, OnHand(lot)));
        Assert.Equal(At.AddMinutes(10), lot.WeighedAt);

        await CompleteAsync(lot, first, 60m, At.AddMinutes(5));
        Assert.Equal((100m, 100m), (lot.WeighedKg, OnHand(lot)));
        // The latest completion gives the time of the lot, whichever sheet it is.
        Assert.Equal(At.AddMinutes(10), lot.WeighedAt);
        Assert.Equal(100m, lot.ProductLines.Single().WeighedKg);
    }

    [Fact]
    public async Task Completing_a_sheet_again_moves_the_ledger_by_the_difference_and_the_same_kg_write_nothing()
    {
        var lot = LotOfTwoSheets(out var first, out var second);
        await CompleteAsync(lot, first, 60m, At);
        await CompleteAsync(lot, second, 40m, At);

        await CompleteAsync(lot, first, 70m, At.AddMinutes(1));
        Assert.Equal((110m, 110m), (lot.WeighedKg, OnHand(lot)));

        var rows = stock.Rows.Count;
        await CompleteAsync(lot, second, 40m, At.AddMinutes(2));
        Assert.Equal((110m, 110m, rows), (lot.WeighedKg, OnHand(lot), stock.Rows.Count));
    }

    [Fact]
    public async Task A_sheet_never_completed_adds_no_kg_and_a_corrected_sheet_keeps_its_last_completed_kg()
    {
        var lot = LotOfTwoSheets(out var first, out var second);
        await CompleteAsync(lot, first, 60m, At);

        second.Cages.Add(new HarvestLotCage { Number = 1, Kg = 55m, ProductId = milky });
        first.Cages.Add(new HarvestLotCage { Number = 1, Kg = 62m, ProductId = milky });

        Assert.Equal(60m, LotWeighingTotals.KgOf(lot));
        Assert.True(LotWeighingSheetBuilder.NeedsCompleting(lot, second));
        Assert.True(LotWeighingSheetBuilder.NeedsCompleting(lot, first));
    }

    // ---- The order of a sheet ----

    private HarvestLotSheetService Sheets(List<HarvestLotTraderCage> removed) => new(
        null!, StubProxy.Create<IHarvestLotRepository>(h => h["RemoveTraderCage"] = a => { removed.Add((HarvestLotTraderCage)a[0]!); return null; }), null!, null!, null!, null!, null!,
        new Fakes.FakeCurrentUser(Guid.NewGuid()), new Fakes.FixedTimeProvider(At));

    private static (HarvestLot Lot, HarvestLotWeighingSheet Sheet, HarvestLotCageDispute Dispute) AgreedSheetOf(SalesOrder order)
    {
        var lot = new HarvestLot { LotCode = "TH-1" };
        var sheet = LotSheetFactory.Next(lot, order);
        sheet.Cages.Add(new HarvestLotCage { Number = 1, Kg = 41m });
        sheet.TraderCages.Add(new HarvestLotTraderCage { Number = 1, Kg = 40m });
        (sheet.WeighedKg, sheet.WeighedAt) = (41m, At);
        (sheet.WeighingAgreedAt, sheet.WeighingAgreedKg, sheet.WeighingAgreedFor, sheet.WeighingAgreedByAccountId) = (At, 41m, At, order.Customer!.AccountId);
        var dispute = new HarvestLotCageDispute { Round = 1, CageNumber = 1, CooperativeKg = 41m, TraderKg = 40m };
        sheet.CageDisputes.Add(dispute);
        return (lot, sheet, dispute);
    }

    [Fact]
    public void Changing_the_order_to_another_trader_clears_the_agreement_closes_the_open_report_and_takes_the_old_traders_cages_off()
    {
        var (oldTrader, newTrader) = (Guid.NewGuid(), Guid.NewGuid());
        var (lot, sheet, dispute) = AgreedSheetOf(Order("DH000001", account: oldTrader));
        var removed = new List<HarvestLotTraderCage>();
        var other = Order("DH000002", account: newTrader);

        (sheet.SalesOrderId, sheet.SalesOrder) = (other.Id, other);
        Sheets(removed).ReleaseTrader(lot, sheet, oldTrader);

        Assert.False(sheet.IsWeighingAgreed);
        Assert.Null(sheet.WeighingAgreedAt);
        Assert.Equal((CageDisputeAnswer.Kept, At), (dispute.Answer!.Value, dispute.AnsweredAt!.Value));
        Assert.NotNull(dispute.AnswerNote);
        Assert.Empty(sheet.TraderCages);
        Assert.Single(removed);
    }

    [Fact]
    public void Changing_the_order_to_another_order_of_the_same_trader_keeps_their_cages()
    {
        var trader = Guid.NewGuid();
        var (lot, sheet, _) = AgreedSheetOf(Order("DH000001", account: trader));
        var removed = new List<HarvestLotTraderCage>();
        var other = Order("DH000002", account: trader);

        (sheet.SalesOrderId, sheet.SalesOrder) = (other.Id, other);
        Sheets(removed).ReleaseTrader(lot, sheet, trader);

        Assert.False(sheet.IsWeighingAgreed);
        Assert.Single(sheet.TraderCages);
        Assert.Empty(removed);
    }

    [Fact]
    public void Removing_the_order_leaves_a_sheet_with_no_trader()
    {
        var trader = Guid.NewGuid();
        var (lot, sheet, _) = AgreedSheetOf(Order("DH000001", account: trader));

        (sheet.SalesOrderId, sheet.SalesOrder) = (null, null);
        Sheets([]).ReleaseTrader(lot, sheet, trader);

        Assert.Null(SheetOrderFacts.TraderAccountOf(sheet));
        Assert.Empty(sheet.TraderCages);
    }

    // ---- Moving a cage ----

    [Fact]
    public void Whoever_may_weigh_the_lot_moves_a_cage_between_sheets_not_completed_and_only_the_owner_once_one_is()
    {
        var lot = new HarvestLot { LotCode = "TH-1" };
        var (open, other, completed) = (LotSheetFactory.Next(lot, null), LotSheetFactory.Next(lot, null), LotSheetFactory.Next(lot, null));
        completed.WeighedKg = 80m;

        Assert.Null(HarvestLotCageService.MoveRefusal(isOwner: false, open, other));
        Assert.Equal("CAGE_MOVE_REFUSED", HarvestLotCageService.MoveRefusal(isOwner: false, completed, open)!.Details!["reasonCode"]);
        Assert.Equal("CAGE_MOVE_REFUSED", HarvestLotCageService.MoveRefusal(isOwner: false, open, completed)!.Details!["reasonCode"]);
        Assert.Null(HarvestLotCageService.MoveRefusal(isOwner: true, completed, open));
        Assert.Null(HarvestLotCageService.MoveRefusal(isOwner: true, open, completed));
    }

    // ---- An order leaving a harvest plan ----

    [Fact]
    public async Task An_order_cannot_leave_a_plan_while_one_of_its_sheets_on_the_plans_lots_is_invoiced()
    {
        var order = Order("DH000001");
        var (lot, free, invoiced) = (new HarvestLot { LotCode = "TH-1" }, (HarvestLotWeighingSheet?)null, (HarvestLotWeighingSheet?)null);
        (free, invoiced) = (LotSheetFactory.Next(lot, order), LotSheetFactory.Next(lot, order));
        var service = new HarvestLotSheetService(
            null!,
            StubProxy.Create<IHarvestLotRepository>(h =>
            {
                h["SheetsOfOrderForEditAsync"] = _ => new List<HarvestLotWeighingSheet> { free, invoiced };
                h["InvoicedSheetIdsAsync"] = _ => (IReadOnlySet<Guid>)new HashSet<Guid> { invoiced.Id };
            }),
            null!, null!, null!, null!, null!, new Fakes.FakeCurrentUser(Guid.NewGuid()), new Fakes.FixedTimeProvider(At));

        var refused = await service.PlanOrderRefusalAsync(Guid.NewGuid(), [order.Id], CancellationToken.None);

        Assert.Equal(("PLAN_ORDER_INVOICED", "TH-1-P2"), (refused!.Details!["reasonCode"], refused.Details["sheetCode"]));
    }
}
