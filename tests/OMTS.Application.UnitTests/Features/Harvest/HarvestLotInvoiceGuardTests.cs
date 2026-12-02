using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Models;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Entities.Harvest;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>Which lots an invoice of an order may take (decisions of 02/12/2026): not the lot of another open order, and not one whose cages were corrected since its weighing was completed.</summary>
public class HarvestLotInvoiceGuardTests
{
    private readonly Guid order = Guid.NewGuid();

    private static HarvestLot Lot(string code = "TH-1", decimal? weighedKg = 80m) => new() { LotCode = code, WeighedKg = weighedKg };

    private static HarvestLotCage Cage(HarvestLot lot, int number, decimal kg) => new() { LotId = lot.Id, Number = number, Kg = kg };

    private static Task<AppError?> CheckAsync(IReadOnlyList<HarvestLot> lots, Guid? orderId, IReadOnlyList<LotOpenOrder>? open = null, params HarvestLotCage[] cages) =>
        new HarvestLotInvoiceGuard(StubProxy.Create<IHarvestLotRepository>(h =>
        {
            h["OpenOrdersOfAsync"] = _ => (open ?? []).ToList();
            h["CagesOfAsync"] = _ => cages.ToList();
        })).EnsureInvoiceableAsync(lots, orderId, CancellationToken.None);

    [Fact]
    public async Task A_lot_of_another_open_order_is_refused_naming_the_lot_and_that_order()
    {
        var lot = Lot();

        var refused = await CheckAsync([lot], order, [new LotOpenOrder(lot.Id, Guid.NewGuid(), "DH000007")]);

        Assert.NotNull(refused);
        Assert.Equal(ErrorKind.Conflict, refused!.Kind);
        Assert.Equal(("LOT_FOR_ANOTHER_ORDER", "TH-1", "DH000007"), (refused.Details!["reasonCode"], refused.Details["lotCode"], refused.Details["orderCode"]));
    }

    [Fact]
    public async Task A_lot_of_an_open_order_is_refused_to_an_invoice_made_without_an_order()
    {
        var lot = Lot();

        Assert.Equal("LOT_FOR_ANOTHER_ORDER", (await CheckAsync([lot], null, [new LotOpenOrder(lot.Id, Guid.NewGuid(), "DH000007")]))!.Details!["reasonCode"]);
    }

    [Fact]
    public async Task A_lot_is_sold_to_its_own_order_and_to_any_order_once_its_order_is_over_or_when_it_has_none()
    {
        var lot = Lot();

        Assert.Null(await CheckAsync([lot], order, [new LotOpenOrder(lot.Id, order, "DH000001")]));
        Assert.Null(await CheckAsync([lot], order));
        Assert.Null(await CheckAsync([lot], null));
    }

    [Fact]
    public async Task A_lot_of_an_older_plan_with_several_open_orders_is_sold_to_each_of_them()
    {
        var lot = Lot();
        LotOpenOrder[] open = [new(lot.Id, Guid.NewGuid(), "DH000002"), new(lot.Id, order, "DH000001")];

        Assert.Null(await CheckAsync([lot], order, open));
        Assert.Equal("DH000002", Assert.Single(HarvestLotInvoiceGuard.HoldingBack(open[..1], order)).OrderCode);
    }

    [Fact]
    public async Task A_lot_with_a_cage_corrected_since_its_weighing_was_completed_is_refused_until_it_is_completed_again()
    {
        var lot = Lot(weighedKg: 80m);

        var refused = await CheckAsync([lot], order, null, Cage(lot, 1, 40m), Cage(lot, 2, 38m));

        Assert.Equal(("WEIGHING_NOT_COMPLETED", "TH-1"), (refused!.Details!["reasonCode"], refused.Details["lotCode"]));
        Assert.Null(await CheckAsync([lot], order, null, Cage(lot, 1, 40m), Cage(lot, 2, 40m)));
    }

    [Fact]
    public async Task A_lot_weighed_before_the_cages_or_not_weighed_yet_is_left_to_the_other_checks()
    {
        var unweighed = Lot(weighedKg: null);

        Assert.Null(await CheckAsync([Lot()], order));
        Assert.Null(await CheckAsync([unweighed], order, null, Cage(unweighed, 1, 40m)));
        Assert.Null(await CheckAsync([], order));
    }

    [Fact]
    public async Task The_cages_of_one_lot_are_not_counted_for_another()
    {
        var (fine, corrected) = (Lot("TH-1", 40m), Lot("TH-2", 40m));

        var refused = await CheckAsync([fine, corrected], order, null, Cage(fine, 1, 40m), Cage(corrected, 1, 39m));

        Assert.Equal("TH-2", refused!.Details!["lotCode"]);
    }
}
