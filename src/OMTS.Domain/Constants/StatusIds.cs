namespace OMTS.Domain.Constants;

/// <summary>
/// Fixed primary keys of the seeded Status catalog (Table 3.4-1 and 3.4.3). Status codes are fixed by
/// the SRS (BR-29), so the ids are stable and safe to reference from code. Ids are grouped by hundreds.
/// </summary>
public static class StatusIds
{

    public static class Usage
    {
        public const int InUse = 101;
        public const int Discontinued = 102;
    }

    public static class Account
    {
        public const int Active = 301;
        public const int Locked = 302;

        /// <summary>Trader who asked for an account from the Zalo Mini App; cannot log in until approved.</summary>
        public const int PendingApproval = 303;

        /// <summary>The Cooperative Owner refused the request; the person may ask again.</summary>
        public const int Rejected = 304;

        /// <summary>"Xóa người dùng": the Owner removed the account; it keeps its row (so history still shows the name) but is hidden from lists and can never log in.</summary>
        public const int Deleted = 305;
    }

    public static class Employee
    {
        public const int Working = 401;
        public const int Left = 402;
    }

    public static class AccessGrant
    {
        public const int Effective = 501;
        public const int Revoked = 502;
    }

    public static class CultivationCycle
    {
        public const int Open = 601;
        public const int Closed = 602;
    }

    // 701–704 were the Draft/Confirmed/Corrected/Voided water statuses of the SRS 22/10 model (removed in OMTS-219).
    // 801–1603 belonged to the SRS 22/10 order, harvest, traceability, claim and labor model (removed in
    // OMTS-216); new groups take fresh hundreds so a removed id is never reused with another meaning.

    public static class PurchaseReceipt
    {
        public const int Draft = 1701;
        public const int Completed = 1702;
        public const int Cancelled = 1703;
    }

    public static class SupplierPayment
    {
        public const int Recorded = 1801;
        public const int Cancelled = 1802;
    }

    public static class Payroll
    {
        public const int Draft = 3401;
        public const int Finalized = 3404;

        /// <summary>The web contract's "Creating": a sheet being made. Sheets are made in one step, so a stored one is never in it.</summary>
        public const int Creating = 3405;

        /// <summary>The web contract's "Cancelled": a sheet dropped before it was finalized; it no longer counts anywhere.</summary>
        public const int Cancelled = 3406;

        /// <summary>The web contract's "Provisional" is the catalog's Draft: lines follow the current records and nothing is locked.</summary>
        public const int Provisional = Draft;
    }

    /// <summary>STD-EMPLOYEE-REQUEST (BR-LABOR-08): a reviewed or cancelled request does not change any more.</summary>
    public static class EmployeeRequest
    {
        public const int AwaitingReview = 3801;
        public const int Approved = 3802;
        public const int Rejected = 3803;
        public const int Cancelled = 3804;
    }

    public static class PurchaseReturn
    {
        public const int Recorded = 1901;
        public const int Cancelled = 1902;

        /// <summary>Saved but not completed: holds no quantity, lowers no debt and is removed rather than cancelled.</summary>
        public const int Draft = 1903;
    }

    /// <summary>LANE (BR-FARM-04): a lane taken off the end of a raft is Removed, never deleted, and may return to In Use.</summary>
    public static class Lane
    {
        public const int InUse = 2001;
        public const int Removed = 2002;
    }

    /// <summary>HARVEST_LOT (BR-HARVEST-04): a new lot waits for its weighing; Open and Reopened lots are for sale; a Closed lot can be reopened by the system or, when it was closed by hand or by the time limit, by a Zone Manager or the Owner.</summary>
    public static class HarvestLot
    {
        public const int AwaitingWeighing = 2904;
        public const int Open = 2901;
        public const int Reopened = 2902;
        public const int Closed = 2903;
    }

    public static class MessageDelivery
    {
        public const int Sending = 1601;
        public const int Sent = 1602;
        public const int NotSent = 1603;
    }

    public static class WaterMeasurement
    {
        public const int Active = 2101;
        public const int Voided = 2102;
    }

    /// <summary>SALE-01 to SALE-03; Fulfilled is worked out from the invoices, not stored (BR-SALE-01).</summary>
    public static class PurchaseRequest
    {
        public const int AwaitingResponse = 3201;
        public const int Accepted = 3202;
        public const int Declined = 3203;
        public const int Cancelled = 3204;
        public const int AwaitingStaff = 3205;

        /// <summary>The Owner turned the request into an order (Đặt hàng): the request is finished and the order carries on.</summary>
        public const int Ordered = 3206;

        /// <summary>The Owner proposed other cages or another price (owner decision of 29/11/2026): the trader agrees, or refuses and the request is cancelled.</summary>
        public const int AwaitingTraderAgreement = 3207;
    }

    /// <summary>
    /// STD-QUALITY-CLAIM (BR-CLAIM-02, BF-05.1): the Owner accepts or rejects once; an accepted claim waits for the trader (Offer made) to choose a return or ask for a price cut, and a price cut
    /// goes back and forth (Price cut requested, Offer made) until one side agrees: Accepted, then Resolved when the return or the price adjustment is recorded.
    /// </summary>
    public static class QualityClaim
    {
        public const int AwaitingResponse = 3701;
        public const int Rejected = 3702;
        public const int Accepted = 3703;
        public const int OfferMade = 3704;
        public const int OfferDeclined = 3705;

        /// <summary>The accepted offer was carried out: a sales return or a price adjustment that stands is linked to the claim. Cancelling it brings the claim back to Accepted.</summary>
        public const int Resolved = 3706;

        /// <summary>The trader asked for a price cut of an amount (decision of 01/12/2026): the Owner approves it, or answers with another amount or none, which brings the claim back to Offer made.</summary>
        public const int PriceCutRequested = 3707;
    }

    /// <summary>STD-SALES-INVOICE (BR-SALE-08): saved only when paid or put on the debt, so no draft; Paid and the delivery status are worked out.</summary>
    public static class SalesInvoice
    {
        public const int Completed = 3501;
        public const int Cancelled = 3502;
    }

    /// <summary>STD-SALES-RETURN (BR-CLAIM-03): Recorded counts in the debt, the lots and the reports; a Cancelled one counts nowhere.</summary>
    public static class SalesReturn
    {
        public const int Recorded = 4101;
        public const int Cancelled = 4102;
    }

    /// <summary>STD-CUSTOMER-PAYMENT (BR-DEBT-03): counts in the debt from its recording, also while Awaiting confirmation; Pending transfer counts nowhere until the transfer arrives.</summary>
    public static class CustomerPayment
    {
        public const int AwaitingConfirmation = 3601;
        public const int Completed = 3602;
        public const int Cancelled = 3603;
        public const int PendingTransfer = 3604;
    }

    /// <summary>NURSERY_BATCH (ươm giống, 12/11/2026): a Completed batch is not cancelled; only a Nursing one is edited or cancelled.</summary>
    public static class NurseryBatch
    {
        public const int Nursing = 4001;
        public const int Completed = 4002;
        public const int Cancelled = 4003;

        /// <summary>v2 (13/11/2026): the batch was closed, the pieces left in the pool are written off as loss.</summary>
        public const int Closed = 4004;
    }

    /// <summary>An input issue: a Draft holds no quantity and is removed; Completed writes the movements; Cancelled counts nowhere.</summary>
    public static class InputIssue
    {
        public const int Draft = 3901;
        public const int Completed = 3902;
        public const int Cancelled = 3903;
    }

    /// <summary>A product disposal (XHS): a Draft holds no kg and is removed; Completed writes the product ledger; Cancelled counts nowhere.</summary>
    public static class ProductDisposal
    {
        public const int Draft = 4301;
        public const int Completed = 4302;
        public const int Cancelled = 4303;
    }

    /// <summary>An order of goods (DH): a Draft is being agreed; Delivering once an invoice was saved; Completed or Cancelled end it.</summary>
    public static class SalesOrder
    {
        public const int Draft = 4401;
        public const int Delivering = 4402;
        public const int Completed = 4403;
        public const int Cancelled = 4404;
    }

    /// <summary>
    /// A harvest plan (KHT): a Draft is prepared by the Owner; Assigned ("Đã chốt") once the Owner confirms it, when every line's work-day plan has its people; Harvesting from the first lot or the first lane left out;
    /// Completed by itself when every line has its lot or all its lanes left out; Cancelled ends a plan that has no lot. Received and HandedOver are no longer reached: older plans in them were moved on by the data move.
    /// </summary>
    public static class HarvestPlan
    {
        public const int Draft = 4201;
        public const int Assigned = 4202;
        public const int Harvesting = 4203;
        public const int Completed = 4204;
        public const int Cancelled = 4205;
        public const int Received = 4206;
        public const int HandedOver = 4207;
    }
}
