using OMTS.Application.Common.Models;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Sales.Invoices;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>The rules between an invoice and the weighing sheets of its lots (owner decisions of 29/11 and 03/12/2026): a sheet line sells the kg of its sheet; a line without a sheet sells what is free after the reserve.</summary>
public class SalesInvoiceSheetGuardTests
{
    private static readonly Guid Product = Guid.NewGuid();
    private readonly SalesOrder order = new() { Code = "DH000001", StatusId = StatusIds.SalesOrder.Draft };
    private readonly SalesOrder other = new() { Code = "DH000002", StatusId = StatusIds.SalesOrder.Draft };
    private readonly HarvestLot lot = new() { LotCode = "TH-1", StatusId = StatusIds.HarvestLot.Open, WeighedKg = 100m, ProductLines = [new HarvestLotProductLine { LineNumber = 1, ProductId = Product, CageCount = 2, Kg = 100m }] };

    private HarvestLotWeighingSheet Sheet(SalesOrder? forOrder, decimal? weighedKg, decimal cageKg = 0m)
    {
        var sheet = LotSheetFactory.Next(lot, forOrder);
        sheet.WeighedKg = weighedKg;
        if (cageKg > 0m)
        {
            sheet.Cages.Add(new HarvestLotCage { LotId = lot.Id, SheetId = sheet.Id, Number = 1, Kg = cageKg, ProductId = Product });
        }

        return sheet;
    }

    private static void GiveTrader(HarvestLotWeighingSheet sheet)
    {
        sheet.SalesOrder!.Customer = new Customer { Name = "An", AccountId = Guid.NewGuid() };
        sheet.WeighedAt = DateTimeOffset.UtcNow;
    }

    private static void TraderAgreed(HarvestLotWeighingSheet sheet) =>
        (sheet.WeighingAgreedAt, sheet.WeighingAgreedKg, sheet.WeighingAgreedFor) = (DateTimeOffset.UtcNow, sheet.WeighedKg, sheet.WeighedAt);

    private InvoiceLotCheck Check(Guid? sheetId, decimal kg, Guid? orderId = null, SalesInvoice? invoice = null, params SalesInvoiceLineEntries[] more) =>
        new([new SalesInvoiceLineEntries(1, Product, lot.Id, kg, null, false, SheetId: sheetId), .. more], new Dictionary<Guid, HarvestLot> { [lot.Id] = lot }, orderId ?? order.Id, invoice);

    private static string? Field(AppError? error) => (string?)error?.Details?["field"];

    private static string? Reason(AppError? error) => (string?)error?.Details?["reasonCode"];

    [Fact]
    public void A_completed_sheet_of_the_order_is_sold_at_its_kg()
    {
        var sheet = Sheet(order, 60m);

        Assert.Null(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m), lot.Sheets.ToList(), []));
    }

    [Fact]
    public void A_sheet_of_another_order_or_of_no_order_or_of_no_lot_of_the_invoice_is_refused_on_its_line()
    {
        var (theirs, free) = (Sheet(other, 60m), Sheet(null, 20m));

        Assert.Equal("Line 1 weighing sheet", Field(SalesInvoiceSheetGuard.CheckSheets(Check(theirs.Id, 60m), lot.Sheets.ToList(), [])));
        Assert.Equal("Line 1 weighing sheet", Field(SalesInvoiceSheetGuard.CheckSheets(Check(free.Id, 20m), lot.Sheets.ToList(), [])));
        Assert.Equal("Line 1 weighing sheet", Field(SalesInvoiceSheetGuard.CheckSheets(Check(Guid.NewGuid(), 60m), lot.Sheets.ToList(), [])));
    }

    [Fact]
    public void A_sheet_never_completed_or_with_cages_changed_since_is_refused_naming_the_sheet()
    {
        var neverCompleted = Sheet(order, null);
        var changed = Sheet(order, 60m, cageKg: 58m);

        var first = SalesInvoiceSheetGuard.CheckSheets(Check(neverCompleted.Id, 60m), lot.Sheets.ToList(), []);
        var second = SalesInvoiceSheetGuard.CheckSheets(Check(changed.Id, 60m), lot.Sheets.ToList(), []);

        Assert.Equal(("WEIGHING_NOT_COMPLETED", "TH-1-P1"), (Reason(first), first!.Details!["sheetCode"]));
        Assert.Equal(("WEIGHING_NOT_COMPLETED", "TH-1-P2", ErrorKind.Conflict), (Reason(second), second!.Details!["sheetCode"], second.Kind));
    }

    [Fact]
    public void A_sheet_of_a_trader_is_refused_until_it_is_agreed_and_closed()
    {
        var sheet = Sheet(order, 60m);
        GiveTrader(sheet);

        var refused = SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m), lot.Sheets.ToList(), []);

        Assert.Equal(("WEIGHING_NOT_AGREED", "TH-1", "TH-1-P1"), (Reason(refused), refused!.Details!["lotCode"], refused.Details["sheetCode"]));
        TraderAgreed(sheet);
        Assert.Equal("WEIGHING_NOT_CLOSED", Reason(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m), lot.Sheets.ToList(), [])));
        sheet.WeighingClosedAt = DateTimeOffset.UtcNow;
        Assert.Null(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m), lot.Sheets.ToList(), []));
    }

    [Fact]
    public void Another_kg_than_the_sheet_has_is_refused_on_the_kg_of_the_line()
    {
        var sheet = Sheet(order, 60m);

        Assert.Equal("Line 1 kg", Field(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 59.5m), lot.Sheets.ToList(), [])));
        Assert.Equal("Line 1 kg", Field(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 61m), lot.Sheets.ToList(), [])));
    }

    [Fact]
    public void A_sheet_on_another_invoice_that_stands_is_refused_naming_that_invoice_but_not_when_it_is_the_invoice_being_edited()
    {
        var sheet = Sheet(order, 60m);
        var onOther = new SheetInvoiceLine(sheet.Id, Product, 60m, Guid.NewGuid(), "HD000007");

        var refused = SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m), lot.Sheets.ToList(), [onOther]);

        Assert.Equal(("SHEET_INVOICED", "HD000007"), (Reason(refused), refused!.Details!["invoiceCode"]));
        var own = new SalesInvoice { Code = "HD000007" };
        own.Lines.Add(new SalesInvoiceLine { ProductId = Product, HarvestLotId = lot.Id, WeighingSheetId = sheet.Id, Kg = 60m });
        var onOwn = new SheetInvoiceLine(sheet.Id, Product, 60m, own.Id, "HD000007");
        Assert.Null(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m, invoice: own), lot.Sheets.ToList(), [onOwn]));
    }

    [Fact]
    public void A_line_the_invoice_already_has_from_a_sheet_stays_as_it_was_saved_even_with_the_kg_it_was_typed_with()
    {
        var sheet = Sheet(order, null);
        var invoice = new SalesInvoice { Code = "HD000001" };
        invoice.Lines.Add(new SalesInvoiceLine { ProductId = Product, HarvestLotId = lot.Id, WeighingSheetId = sheet.Id, Kg = 45m });

        Assert.Null(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 45m, invoice: invoice), lot.Sheets.ToList(), []));
        Assert.Equal("Line 1 kg", Field(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 46m, invoice: invoice), lot.Sheets.ToList(), [])));
    }

    [Fact]
    public void A_sheet_cannot_be_on_two_lines_for_the_same_product()
    {
        var sheet = Sheet(order, 60m);
        var again = new SalesInvoiceLineEntries(2, Product, lot.Id, 60m, null, false, SheetId: sheet.Id);

        Assert.Equal("Line 2 weighing sheet", Field(SalesInvoiceSheetGuard.CheckSheets(Check(sheet.Id, 60m, more: again), lot.Sheets.ToList(), [])));
    }

    [Fact]
    public void A_line_without_a_sheet_waits_while_the_sheet_of_free_stock_has_cages_changed_since_it_was_completed()
    {
        Sheet(order, 60m, cageKg: 10m);
        var free = Sheet(null, 40m, cageKg: 39m);

        // Another sheet of an order that needs completing does not hold free stock back.
        Assert.Equal("WEIGHING_NOT_COMPLETED", Reason(SalesInvoiceSheetGuard.CheckSheets(Check(null, 5m), lot.Sheets.ToList(), [])));
        free.Cages.Clear();
        free.Cages.Add(new HarvestLotCage { LotId = lot.Id, SheetId = free.Id, Number = 1, Kg = 40m, ProductId = Product });
        Assert.Null(SalesInvoiceSheetGuard.CheckSheets(Check(null, 5m), lot.Sheets.ToList(), []));
    }

    private static Dictionary<(Guid LotId, Guid? ProductId), decimal> Left(HarvestLot lot, decimal kg) => new() { [(lot.Id, Product)] = kg };

    [Fact]
    public void A_walk_in_line_cannot_take_the_kg_reserved_for_the_sheet_of_an_order()
    {
        Sheet(order, 60m);
        Sheet(null, 40m);
        var check = Check(null, 50m, orderId: other.Id);

        var refused = SalesInvoiceSheetGuard.CheckStock(check, lot.Sheets.ToList(), [], Left(lot, 100m));

        Assert.Equal(("LOT_FOR_ANOTHER_ORDER", "TH-1", "DH000001", 40m, 50m), (Reason(refused), refused!.Details!["lotCode"], refused.Details["orderCode"], refused.Details["freeKg"], refused.Details["requestedKg"]));
        Assert.Null(SalesInvoiceSheetGuard.CheckStock(Check(null, 40m, orderId: other.Id), lot.Sheets.ToList(), [], Left(lot, 100m)));
    }

    [Fact]
    public void A_sheet_line_takes_its_own_kg_out_of_the_reserve_so_it_is_never_held_back_by_itself()
    {
        var mine = Sheet(order, 60m);
        Sheet(other, 40m);

        Assert.Null(SalesInvoiceSheetGuard.CheckStock(Check(mine.Id, 60m), lot.Sheets.ToList(), [], Left(lot, 100m)));
        // The other order's sheet keeps its 40 kg: a sheetless line for 41 kg after taking mine finds only free stock, none.
        Assert.Equal("LOT_FOR_ANOTHER_ORDER", Reason(SalesInvoiceSheetGuard.CheckStock(Check(null, 1m), lot.Sheets.ToList(), [], Left(lot, 40m))));
    }

    [Fact]
    public void A_line_over_what_the_lot_holds_is_refused_as_not_enough_kg_not_as_held_for_an_order()
    {
        Sheet(order, 60m);

        var refused = SalesInvoiceSheetGuard.CheckStock(Check(null, 120m, orderId: other.Id), lot.Sheets.ToList(), [], Left(lot, 100m));

        Assert.Equal("MSG-SALE-25", refused!.Message.Code);
        Assert.Null(refused.Details);
    }

    [Fact]
    public void An_edit_gets_back_what_the_invoice_took_and_is_never_refused_for_keeping_or_lowering_it()
    {
        var mine = Sheet(order, 60m);
        Sheet(other, 40m);
        var invoice = new SalesInvoice { Code = "HD000001" };
        invoice.Lines.Add(new SalesInvoiceLine { ProductId = Product, HarvestLotId = lot.Id, WeighingSheetId = mine.Id, Kg = 60m });
        var sold = new SheetInvoiceLine(mine.Id, Product, 60m, invoice.Id, "HD000001");

        // The lot holds 40 kg now (60 sold): the same line again, or fewer kg, passes.
        Assert.Null(SalesInvoiceSheetGuard.CheckStock(Check(mine.Id, 60m, invoice: invoice), lot.Sheets.ToList(), [sold], Left(lot, 40m)));
        Assert.Null(SalesInvoiceSheetGuard.CheckStock(Check(null, 50m, invoice: invoice), lot.Sheets.ToList(), [sold], Left(lot, 40m)));
        // Taking more than it had, while the other sheet holds 40 kg back, is refused.
        Assert.Equal("LOT_FOR_ANOTHER_ORDER", Reason(SalesInvoiceSheetGuard.CheckStock(Check(null, 61m, invoice: invoice), lot.Sheets.ToList(), [sold], Left(lot, 40m))));
    }

    [Fact]
    public void A_lot_recorded_before_products_is_counted_as_one_stock()
    {
        var whole = new HarvestLot { LotCode = "TH-9", StatusId = StatusIds.HarvestLot.Open, WeighedKg = 80m };
        var sheet = LotSheetFactory.Next(whole, order);
        sheet.WeighedKg = 50m;
        var check = new InvoiceLotCheck([new SalesInvoiceLineEntries(1, Product, whole.Id, 40m, null, false)], new Dictionary<Guid, HarvestLot> { [whole.Id] = whole }, other.Id);

        var refused = SalesInvoiceSheetGuard.CheckStock(check, whole.Sheets.ToList(), [], new Dictionary<(Guid, Guid?), decimal> { [(whole.Id, null)] = 80m });

        Assert.Equal("LOT_FOR_ANOTHER_ORDER", Reason(refused));
    }

    [Fact]
    public void An_edit_keeps_a_sheet_for_a_line_that_names_none_with_the_same_lot_product_and_kg_and_each_sheet_once()
    {
        var sheet = Guid.NewGuid();
        var saved = new[] { new SalesInvoiceLine { ProductId = Product, HarvestLotId = lot.Id, WeighingSheetId = sheet, Kg = 60m }, new SalesInvoiceLine { ProductId = Product, HarvestLotId = lot.Id, Kg = 5m } };
        SalesInvoiceLineEntries[] entered =
        [
            new(1, Product, lot.Id, 60m, null, false),
            new(2, Product, lot.Id, 60m, null, false),
            new(3, Product, lot.Id, 5m, null, false),
        ];

        var kept = SalesInvoiceEditPlanner.KeepSheets(entered, saved);

        Assert.Equal([sheet, null, null], kept.Select(l => l.SheetId));
        Assert.Equal([null, null, null], SalesInvoiceEditPlanner.KeepSheets([entered[0] with { Kg = 59m }, entered[1] with { Kg = 58m }, entered[2]], saved).Select(l => l.SheetId));
    }
}
