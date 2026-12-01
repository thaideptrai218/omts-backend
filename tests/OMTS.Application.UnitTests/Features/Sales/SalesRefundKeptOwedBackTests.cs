using OMTS.Application.Features.Sales.Refunds;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>BF-05.1 (decision of 01/12/2026): a return or a price cut saved without a refund method pays nothing back now; the Accountant does it later.</summary>
public class SalesRefundKeptOwedBackTests
{
    [Fact]
    public void Nothing_paid_back_now_leaves_the_whole_value_on_the_debt()
    {
        // 300,000 returned on a debt of 100,000: 100,000 lowers it and 200,000 would be paid back now.
        var split = SalesRefundMath.Split(300_000m, 100_000m);
        Assert.Equal(new SalesRefundSplit(100_000m, 200_000m), split);

        // Kept owed back: the debt takes it all and goes to -200,000, which the Accountant pays back or keeps for the next invoices.
        var kept = split.KeptOwedBack();
        Assert.Equal(new SalesRefundSplit(300_000m, 0m), kept);
        Assert.Equal(-200_000m, SalesRefundMath.DebtAfter(100_000m, 300_000m, kept.RefundPart));
    }
}
