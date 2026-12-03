using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Models;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Notifications;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Farming;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>The daily close check leaves a lot open while kg are reserved for the order of a weighing sheet, and tells the Owners once (decision of 03/12/2026).</summary>
public class HarvestLotAutoCloseServiceTests
{
    private static readonly DateOnly Weighed = new(2026, 12, 1);

    // With 3 days a lot weighed on 1/12 is closed by the check of 5/12; the check of 4/12 warns.
    private static readonly DateOnly DueDay = Weighed.AddDays(4);

    private readonly List<NotificationContent> sent = [];
    private readonly Guid owner = Guid.NewGuid();
    private int saves;

    private HarvestLot LotWithSheet(SalesOrder? order, decimal kg)
    {
        var lot = new HarvestLot { LotCode = "TH-1", StatusId = StatusIds.HarvestLot.Open, WeighedKg = kg, WeighedOn = Weighed, Raft = new Raft { Code = "B01" } };
        LotSheetFactory.Next(lot, order).WeighedKg = kg;
        return lot;
    }

    private HarvestLotAutoCloseService Service(HarvestLot lot, IReadOnlyList<SheetInvoiceLine>? invoiced = null) => new(
        StubProxy.Create<IHarvestLotRepository>(h =>
        {
            h["GetForEditAsync"] = _ => lot;
            h["SheetInvoiceLinesAsync"] = _ => invoiced ?? [];
        }),
        StubProxy.Create<ICooperativeRepository>(h => h["GetCurrentAsync"] = _ => new Cooperative { DaysBeforeAutoClose = 3 }),
        StubProxy.Create<IHarvestLotSalesQuery>(_ => { }),
        new PendingSaleLotQuery(StubProxy.Create<IPendingSaleRepository>(_ => { })),
        // Closing is never reached when kg are reserved: a call would fail the test.
        new HarvestLotStatusService(null!, null!, null!, null!),
        new HarvestLotNotifier(
            StubProxy.Create<IZoneRecipientQuery>(h =>
            {
                h["GetCooperativeOwnersAsync"] = _ => (IReadOnlyList<Guid>)[owner];
                h["GetZoneManagersOrOwnersAsync"] = _ => (IReadOnlyList<Guid>)[owner];
            }),
            null!,
            StubProxy.Create<INotificationDispatcher>(h => h["NotifyAsync"] = args =>
            {
                sent.Add((NotificationContent)args[1]!);
                return null;
            })),
        StubProxy.Create<IUnitOfWork>(h => h["SaveChangesAsync"] = _ => ++saves));

    [Fact]
    public async Task A_lot_due_to_close_with_kg_reserved_for_an_open_order_stays_open_and_the_owners_are_told_once()
    {
        var lot = LotWithSheet(new SalesOrder { Code = "DH000001", StatusId = StatusIds.SalesOrder.Delivering }, 60m);
        var service = Service(lot);

        Assert.Equal(HarvestLotAutoCloseOutcome.Warned, await service.CheckAsync(lot.Id, DueDay, CancellationToken.None));

        Assert.Equal(StatusIds.HarvestLot.Open, lot.StatusId);
        var notice = Assert.Single(sent);
        Assert.Equal(NotificationTypes.HarvestLotAutoCloseWarning, notice.Type);
        Assert.Contains("còn 60 kg đang giữ cho đơn", notice.Message.Text);
        Assert.Equal(DueDay, lot.AutoCloseWarnedFor);

        // The next days of the same lot send nothing more.
        Assert.Equal(HarvestLotAutoCloseOutcome.Nothing, await service.CheckAsync(lot.Id, DueDay, CancellationToken.None));
        Assert.Equal(HarvestLotAutoCloseOutcome.Nothing, await service.CheckAsync(lot.Id, DueDay.AddDays(1), CancellationToken.None));
        Assert.Single(sent);
        Assert.Equal(1, saves);
    }

    [Fact]
    public async Task The_check_of_the_day_before_tells_that_the_lot_stays_open_instead_of_that_it_closes()
    {
        var lot = LotWithSheet(new SalesOrder { Code = "DH000001", StatusId = StatusIds.SalesOrder.Draft }, 60m);

        Assert.Equal(HarvestLotAutoCloseOutcome.Warned, await Service(lot).CheckAsync(lot.Id, DueDay.AddDays(-1), CancellationToken.None));

        Assert.Contains("chưa đóng", Assert.Single(sent).Message.Text);
    }

    [Fact]
    public async Task A_lot_whose_sheet_is_not_for_an_open_order_gets_the_usual_warning_the_day_before()
    {
        var lot = LotWithSheet(null, 60m);

        Assert.Equal(HarvestLotAutoCloseOutcome.Warned, await Service(lot).CheckAsync(lot.Id, DueDay.AddDays(-1), CancellationToken.None));

        Assert.Equal(MessageCodes.Harvest05, Assert.Single(sent).Message.Code);
    }

    [Fact]
    public void Only_a_lot_with_reserved_kg_is_held_back()
    {
        Assert.True(HarvestLotAutoCloseRule.HoldsBack(0.001m));
        Assert.False(HarvestLotAutoCloseRule.HoldsBack(0m));
    }
}
