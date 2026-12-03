using OMTS.Application.Common.Models;
using OMTS.Application.Features.Harvest;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>The kg of a lot held for the orders of its weighing sheets (owner decision of 03/12/2026) and what is free to sell after them.</summary>
public class HarvestLotReserveTests
{
    private static readonly Guid Product = Guid.NewGuid();

    private static SalesOrder Order(int statusId = StatusIds.SalesOrder.Draft) => new() { Code = $"DH{Guid.NewGuid().ToString("N")[..6]}", StatusId = statusId };

    private static HarvestLot Lot(params Guid[] products) => new()
    {
        LotCode = "TH-1",
        ProductLines = [.. products.Select((p, i) => new HarvestLotProductLine { LineNumber = i + 1, ProductId = p, CageCount = 1, Kg = 1 })],
    };

    private static HarvestLotWeighingSheet Sheet(HarvestLot lot, SalesOrder? order, decimal? weighedKg)
    {
        var sheet = LotSheetFactory.Next(lot, order);
        sheet.WeighedKg = weighedKg;
        return sheet;
    }

    private static SheetInvoiceLine Sold(HarvestLotWeighingSheet sheet, decimal kg, Guid? product = null) => new(sheet.Id, product ?? Product, kg, Guid.NewGuid(), "HD000001");

    [Fact]
    public void Two_sheets_of_open_orders_reserve_their_kg_until_an_invoice_line_sells_them()
    {
        var lot = Lot(Product);
        var (a, b) = (Sheet(lot, Order(), 60m), Sheet(lot, Order(), 40m));

        Assert.Equal(100m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, []));
        Assert.Equal(40m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, [Sold(a, 60m)]));
        Assert.Equal(0m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, [Sold(a, 60m), Sold(b, 40m)]));
    }

    [Fact]
    public void An_invoice_that_sold_fewer_kg_than_the_sheet_weighed_leaves_the_rest_reserved_and_one_that_sold_more_reserves_nothing()
    {
        var lot = Lot(Product);
        var sheet = Sheet(lot, Order(), 60m);

        Assert.Equal(10m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, [Sold(sheet, 50m)]));
        Assert.Equal(0m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, [Sold(sheet, 75m)]));
    }

    [Fact]
    public void A_cancelled_invoice_has_no_lines_so_its_sheet_is_reserved_again()
    {
        var lot = Lot(Product);
        var sheet = Sheet(lot, Order(), 60m);
        var standing = new[] { Sold(sheet, 60m) };

        Assert.Equal(0m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, standing));
        // The repository leaves out the lines of a cancelled invoice.
        Assert.Equal(60m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, []));
    }

    [Fact]
    public void A_sheet_without_an_order_or_with_an_order_that_is_over_reserves_nothing()
    {
        var lot = Lot(Product);
        Sheet(lot, null, 30m);
        Sheet(lot, Order(StatusIds.SalesOrder.Completed), 20m);
        Sheet(lot, Order(StatusIds.SalesOrder.Cancelled), 10m);

        Assert.Equal(0m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, []));
    }

    [Fact]
    public void A_sheet_never_completed_holds_no_kg()
    {
        var lot = Lot(Product);
        Sheet(lot, Order(), null);

        Assert.Equal(0m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, []));
    }

    [Fact]
    public void The_reserve_of_a_lot_with_several_lines_is_worked_out_by_product_from_the_cages()
    {
        var other = Guid.NewGuid();
        var lot = Lot(Product, other);
        var sheet = Sheet(lot, Order(), 100m);
        sheet.Cages.Add(new HarvestLotCage { LotId = lot.Id, SheetId = sheet.Id, Number = 1, Kg = 70m, ProductId = Product });
        sheet.Cages.Add(new HarvestLotCage { LotId = lot.Id, SheetId = sheet.Id, Number = 2, Kg = 30m, ProductId = other });

        Assert.Equal(70m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, []));
        Assert.Equal(30m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, other, []));
        Assert.Equal(100m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, null, []));
        Assert.Equal(40m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, [Sold(sheet, 30m)]));
    }

    [Fact]
    public void A_lot_with_one_line_puts_all_the_kg_of_its_sheets_on_that_product_and_none_on_another()
    {
        var lot = Lot(Product);
        Sheet(lot, Order(), 55m);

        Assert.Equal(55m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Product, []));
        Assert.Equal(0m, HarvestLotReserve.ReservedKg(lot, lot.Sheets, Guid.NewGuid(), []));
    }

    [Fact]
    public void Free_kg_are_what_is_left_less_what_is_reserved_and_never_below_zero()
    {
        Assert.Equal(40m, HarvestLotReserve.FreeKg(100m, 60m));
        Assert.Equal(0m, HarvestLotReserve.FreeKg(50m, 60m));
    }

    [Fact]
    public void The_sheets_of_another_lot_are_not_counted()
    {
        var (mine, other) = (Lot(Product), Lot(Product));
        Sheet(other, Order(), 80m);

        Assert.Equal(0m, HarvestLotReserve.ReservedKg(mine, other.Sheets, Product, []));
    }

    private static SalesOrderLine OrderLine(Guid product, decimal quantity, decimal factor) => new() { ProductId = product, Quantity = quantity, Factor = factor };

    [Fact]
    public void The_ordered_kg_of_a_sheet_count_the_order_lines_of_the_products_the_lot_holds()
    {
        var other = Guid.NewGuid();
        var order = Order();
        order.Lines = [OrderLine(Product, 3m, 20m), OrderLine(Product, 50m, 1m), OrderLine(other, 4m, 25m)];
        var lot = Lot(Product);
        var sheet = Sheet(lot, order, null);

        Assert.Equal(110m, SheetOrderFacts.OrderedKgOf(lot, sheet));
        Assert.Equal(210m, SheetOrderFacts.OrderedKg(order));
        Assert.Equal(210m, SheetOrderFacts.OrderedKgOf(Lot(), Sheet(Lot(), order, null)));
        Assert.Null(SheetOrderFacts.OrderedKgOf(lot, Sheet(lot, null, null)));
    }
}
