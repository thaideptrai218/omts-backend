using OMTS.Application.Features.Purchasing;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Purchasing;
using OMTS.Domain.Entities.Sales;

namespace OMTS.Application.Features.Sales;

/// <summary>
/// The output VAT rules of sales as pure functions, so they are unit tested. The price of a line is without VAT; a line has the rate it took (from the product, or from the order line it delivers) and the Owner or
/// the Zone Manager may change it per line. The VAT of a line is its amount × the percent, rounded half up to the dong, so a document's VAT is the sum of rounded line VATs and never a rounded sum.
/// A document is the goods (the sum of the line amounts) plus the VAT; the discount, the other charges and the price cuts of an invoice apply to that total and do not change the VAT.
/// </summary>
public static class SalesVat
{
    /// <summary>The output VAT of one line, half up to the dong: 1,000,000 at 8% is 80,000; 12,345 at 8% is 987.6, so 988. No percent (KCT) and 0% give 0.</summary>
    public static decimal LineVat(decimal lineAmount, decimal? percent) =>
        percent is > 0m ? PurchaseMoney.RoundHalfUp(lineAmount * percent.Value / 100m) : 0m;

    /// <summary>The output VAT of a document: the sum of the VAT of its lines.</summary>
    public static decimal Total(IEnumerable<decimal> lineVats) => lineVats.Sum();

    /// <summary>The rate a new product and a new order line start with: the active sales default; KCT when none is.</summary>
    public static VatRate DefaultRate(IReadOnlyDictionary<Guid, VatRate> catalogue) =>
        catalogue.Values.Where(r => r.IsActive && r.IsSalesDefault).OrderBy(r => r.SortOrder).FirstOrDefault() ?? catalogue[VatRateIds.Kct];

    /// <summary>The rate of a product as a line of a new document takes it; KCT when the rate is gone from the list.</summary>
    public static VatSnapshot ProductRate(Guid productRateId, IReadOnlyDictionary<Guid, VatRate> catalogue) =>
        catalogue.TryGetValue(productRateId, out var rate) ? VatSnapshot.Of(rate) : VatSnapshot.Kct;

    /// <summary>
    /// The rate of a line. A rate sent takes the percent it has now, unless it is the rate of the kept line or of the order line that the screen read and sends back (the line keeps the percent it took); a rate
    /// that is not in the list, or is out of use, is refused (null). Without a rate sent, a kept line keeps its snapshot, a line that delivers an order line takes the rate of that line, and any other line takes the
    /// rate of its product.
    /// </summary>
    /// <param name="requestedRateId">The rate the entry names; null leaves it to the rules below.</param>
    /// <param name="kept">The snapshot of the line that is being edited (same product and unit); null for a new line.</param>
    /// <param name="inherited">The snapshot of the order line an invoice line delivers; null otherwise.</param>
    /// <param name="productRateId">The sales VAT rate of the product now.</param>
    public static VatSnapshot? ForLine(Guid? requestedRateId, VatSnapshot? kept, VatSnapshot? inherited, Guid productRateId, IReadOnlyDictionary<Guid, VatRate> catalogue)
    {
        if (requestedRateId is { } requested)
        {
            if (kept is { RateId: { } keptId } && keptId == requested)
            {
                return kept;
            }

            if (inherited is { RateId: { } inheritedId } && inheritedId == requested)
            {
                return inherited;
            }

            return catalogue.TryGetValue(requested, out var rate) && rate.IsActive ? VatSnapshot.Of(rate) : null;
        }

        return kept ?? inherited ?? ProductRate(productRateId, catalogue);
    }
}
