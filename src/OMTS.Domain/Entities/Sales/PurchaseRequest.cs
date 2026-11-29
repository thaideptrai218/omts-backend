using OMTS.Domain.Common;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Sales;

/// <summary>
/// A notification that a trader sends in the app, not an order (SALE-01, BR-SALE-01): one product, how many whole cages and the
/// pickup date (decision of 08/11/2026: requests are in cages; the kg of each cage is entered when it is weighed at the port), and
/// since 29/11/2026 the price per kg the trader offers. It reserves no oysters. The Owner may propose other cages or another price
/// first; the trader agrees, and the agreed terms go on, or refuses, and the request is cancelled. "Fulfilled" is not a status: it is
/// worked out from the invoices linked to the request.
/// </summary>
public class PurchaseRequest : AuditableEntity, IHasStatus
{
    public string Code { get; set; } = string.Empty;
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public Guid ProductId { get; set; }
    public Product Product { get; set; } = null!;
    public string ProductName { get; set; } = string.Empty;
    public int RequestedCages { get; set; }

    /// <summary>
    /// The price of one kg of oysters the trader offers, whole VND (owner decisions of 29/11/2026); null on a request sent before them. The cages asked times the estimated kg of a
    /// cage give the estimated kg the price applies to; the kg sold are weighed at the port.
    /// </summary>
    public decimal? PricePerKg { get; set; }
    public DateOnly PickupDate { get; set; }
    public string? Note { get; set; }
    public Guid ClientOperationId { get; set; }

    /// <summary>
    /// The Cooperative Owner who recorded the request for a customer who orders by phone or in person rather than in the app (OMTS-223);
    /// null when the trader sent it. Such a request goes on as one sent in the app, and the Owner may cancel it.
    /// </summary>
    public Guid? PlacedByAccountId { get; set; }
    public int StatusId { get; set; } = StatusIds.PurchaseRequest.AwaitingResponse;
    public Status Status { get; set; } = null!;
    public int? AcceptedCages { get; set; }
    /// <summary>The date the Owner agreed; the trader's date is <see cref="PickupDate"/>.</summary>
    public DateOnly? AgreedPickupDate { get; set; }
    /// <summary>Lets the Zone Manager save the linked invoices as Pay later (BR-SALE-07).</summary>
    public bool? PayLaterAgreed { get; set; }
    public string? ResponseNote { get; set; }

    /// <summary>
    /// The terms the Owner proposed instead of the trader's (owner decision of 29/11/2026): fewer cages or another price per kg. Kept
    /// once answered; the request is Awaiting trader agreement until then.
    /// </summary>
    public int? ProposedCages { get; set; }
    public decimal? ProposedPricePerKg { get; set; }

    /// <summary>The pickup date proposed with the cages and the price: the date of the terms then when the Owner keeps it.</summary>
    public DateOnly? ProposedPickupDate { get; set; }
    public string? ProposalNote { get; set; }
    public DateTimeOffset? ProposedAt { get; set; }
    public Guid? ProposedByAccountId { get; set; }

    /// <summary>
    /// When the trader agreed to the proposal: the proposed cages, price and date became the terms of the request (<see cref="RequestedCages"/>, <see cref="PricePerKg"/>,
    /// <see cref="PickupDate"/>), and the proposal is kept as the last one agreed.
    /// </summary>
    public DateTimeOffset? ProposalAgreedAt { get; set; }

    /// <summary>
    /// When the trader last answered a proposal with other terms (owner decision of 29/11/2026): the cages, price and date the trader sent replaced the terms of the
    /// request, which waits for the Owner again, and the proposal was cleared. <see cref="CounterNote"/> is the trader's message with them.
    /// </summary>
    public DateTimeOffset? CounteredAt { get; set; }
    public string? CounterNote { get; set; }
    public DateTimeOffset? RespondedAt { get; set; }
    public Guid? RespondedByAccountId { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public DateTimeOffset SentAt { get; set; }

    /// <summary>
    /// When the Cooperative Owner marked the harvest of the request done (decision of 11/11/2026): no harvest lot is added to it after this.
    /// Not a status: the Owner may clear it again.
    /// </summary>
    public DateTimeOffset? HarvestCompletedAt { get; set; }
    public Guid? HarvestCompletedByAccountId { get; set; }
    public int? PlannedCages { get; set; }
    public DateOnly? WorkDate { get; set; }
    public DateOnly? PlannedPickupDate { get; set; }
    public int? CagesPerEmployeePerDay { get; set; }
    public string? StaffingNote { get; set; }
    public ICollection<PurchaseShiftInvitation> ShiftInvitations { get; set; } = [];
    public WorkDayPlan? WorkDayPlan { get; set; }
}
