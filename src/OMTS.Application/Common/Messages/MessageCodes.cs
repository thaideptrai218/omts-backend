namespace OMTS.Application.Common.Messages;

/// <summary>
/// The message codes the API sends. The top-level constants are codes of the SRS 27/10/2026 catalogue (Part V §2);
/// <see cref="Legacy"/> holds the codes of the old list (MSGnn, 01/10/2026) and the technical codes.
/// </summary>
public static class MessageCodes
{
    public const string Gen01 = "MSG-GEN-01";
    public const string Gen02 = "MSG-GEN-02";
    public const string Gen03 = "MSG-GEN-03";
    public const string Gen04 = "MSG-GEN-04";
    public const string Gen05 = "MSG-GEN-05";
    public const string Gen06 = "MSG-GEN-06";
    public const string Gen08 = "MSG-GEN-08";
    public const string Gen09 = "MSG-GEN-09";
    public const string Gen10 = "MSG-GEN-10";
    public const string Gen11 = "MSG-GEN-11";

    public const string Farm01 = "MSG-FARM-01";
    public const string Farm02 = "MSG-FARM-02";

    public const string Cycle01 = "MSG-CYCLE-01";
    public const string Cycle02 = "MSG-CYCLE-02";
    public const string Cycle03 = "MSG-CYCLE-03";
    public const string Cycle04 = "MSG-CYCLE-04";
    public const string Cycle05 = "MSG-CYCLE-05";
    public const string Cycle06 = "MSG-CYCLE-06";
    public const string Cycle07 = "MSG-CYCLE-07";
    public const string Cycle08 = "MSG-CYCLE-08";

    public const string Harvest01 = "MSG-HARVEST-01";
    public const string Harvest02 = "MSG-HARVEST-02";
    public const string Harvest03 = "MSG-HARVEST-03";
    public const string Harvest04 = "MSG-HARVEST-04";
    public const string Harvest05 = "MSG-HARVEST-05";
    public const string Harvest06 = "MSG-HARVEST-06";
    public const string Harvest07 = "MSG-HARVEST-07";

    public const string Trace01 = "MSG-TRACE-01";
    public const string Trace02 = "MSG-TRACE-02";
    public const string Trace03 = "MSG-TRACE-03";
    public const string Trace04 = "MSG-TRACE-04";
    public const string Trace05 = "MSG-TRACE-05";
    public const string Trace06 = "MSG-TRACE-06";

    public const string Origin01 = "MSG-ORIGIN-01";
    public const string Origin02 = "MSG-ORIGIN-02";
    public const string Origin03 = "MSG-ORIGIN-03";
    public const string Origin04 = "MSG-ORIGIN-04";
    public const string Origin05 = "MSG-ORIGIN-05";

    public const string Water01 = "MSG-WATER-01";
    public const string Water02 = "MSG-WATER-02";
    public const string Water03 = "MSG-WATER-03";
    public const string Water04 = "MSG-WATER-04";
    public const string Water05 = "MSG-WATER-05";
    public const string Water06 = "MSG-WATER-06";

    public const string Account01 = "MSG-ACCOUNT-01";
    public const string Account02 = "MSG-ACCOUNT-02";
    public const string Account03 = "MSG-ACCOUNT-03";
    public const string Account04 = "MSG-ACCOUNT-04";
    public const string Account05 = "MSG-ACCOUNT-05";
    public const string Account06 = "MSG-ACCOUNT-06";
    public const string Account07 = "MSG-ACCOUNT-07";
    public const string Account08 = "MSG-ACCOUNT-08";
    public const string Account09 = "MSG-ACCOUNT-09";
    public const string Account10 = "MSG-ACCOUNT-10";
    public const string Account11 = "MSG-ACCOUNT-11";
    public const string Account13 = "MSG-ACCOUNT-13";
    public const string Account14 = "MSG-ACCOUNT-14";
    public const string Account16 = "MSG-ACCOUNT-16";
    public const string Account17 = "MSG-ACCOUNT-17";
    public const string Account18 = "MSG-ACCOUNT-18";
    public const string Account19 = "MSG-ACCOUNT-19";
    public const string Account20 = "MSG-ACCOUNT-20";
    public const string Account21 = "MSG-ACCOUNT-21";
    public const string Account22 = "MSG-ACCOUNT-22";
    public const string Account23 = "MSG-ACCOUNT-23";

    public const string Purchase01 = "MSG-PURCHASE-01";
    public const string Purchase02 = "MSG-PURCHASE-02";
    public const string Purchase03 = "MSG-PURCHASE-03";
    public const string Purchase04 = "MSG-PURCHASE-04";
    public const string Purchase05 = "MSG-PURCHASE-05";
    public const string Purchase06 = "MSG-PURCHASE-06";
    public const string Purchase07 = "MSG-PURCHASE-07";
    public const string Purchase08 = "MSG-PURCHASE-08";
    public const string Purchase09 = "MSG-PURCHASE-09";
    public const string Purchase10 = "MSG-PURCHASE-10";

    /// <summary>Not in the SRS list of 27/10: the supplier payment SMS of the day reached 80 % of the daily budget (PM decision of 17/11/2026); to be added to the SRS.</summary>
    public const string Purchase11 = "MSG-PURCHASE-11";

    public const string Labor01 = "MSG-LABOR-01";
    public const string Labor02 = "MSG-LABOR-02";
    public const string Labor03 = "MSG-LABOR-03";
    public const string Labor04 = "MSG-LABOR-04";
    public const string Labor06 = "MSG-LABOR-06";
    public const string Labor07 = "MSG-LABOR-07";
    public const string Labor08 = "MSG-LABOR-08";
    public const string Labor09 = "MSG-LABOR-09";
    public const string Labor12 = "MSG-LABOR-12";
    public const string Labor13 = "MSG-LABOR-13";
    public const string Labor14 = "MSG-LABOR-14";
    public const string Labor16 = "MSG-LABOR-16";
    public const string Labor17 = "MSG-LABOR-17";
    public const string Labor18 = "MSG-LABOR-18";
    public const string Labor19 = "MSG-LABOR-19";
    public const string Labor22 = "MSG-LABOR-22";
    public const string Labor23 = "MSG-LABOR-23";
    public const string Labor25 = "MSG-LABOR-25";
    public const string Labor26 = "MSG-LABOR-26";
    public const string Labor28 = "MSG-LABOR-28";
    public const string Labor31 = "MSG-LABOR-31";
    public const string Labor34 = "MSG-LABOR-34";
    public const string Labor37 = "MSG-LABOR-37";

    public const string Debt01 = "MSG-DEBT-01";
    public const string Debt02 = "MSG-DEBT-02";
    public const string Debt03 = "MSG-DEBT-03";
    public const string Debt04 = "MSG-DEBT-04";
    public const string Debt05 = "MSG-DEBT-05";
    public const string Debt06 = "MSG-DEBT-06";

    public const string Sale01 = "MSG-SALE-01";
    public const string Sale02 = "MSG-SALE-02";
    public const string Sale03 = "MSG-SALE-03";
    public const string Sale04 = "MSG-SALE-04";
    public const string Sale05 = "MSG-SALE-05";
    public const string Sale06 = "MSG-SALE-06";
    public const string Sale07 = "MSG-SALE-07";
    public const string Sale08 = "MSG-SALE-08";
    public const string Sale10 = "MSG-SALE-10";
    public const string Sale11 = "MSG-SALE-11";
    public const string Sale12 = "MSG-SALE-12";
    public const string Sale13 = "MSG-SALE-13";
    public const string Sale14 = "MSG-SALE-14";
    public const string Sale15 = "MSG-SALE-15";
    public const string Sale16 = "MSG-SALE-16";
    public const string Sale17 = "MSG-SALE-17";
    public const string Sale18 = "MSG-SALE-18";
    public const string Sale19 = "MSG-SALE-19";
    public const string Sale20 = "MSG-SALE-20";
    public const string Sale21 = "MSG-SALE-21";
    public const string Sale22 = "MSG-SALE-22";
    public const string Sale23 = "MSG-SALE-23";

    /// <summary>Not in the SRS list of 27/10: a sale waiting for its VietQR transfer was stopped by the system at the end of the business day (PM decision of 17/11/2026, #85); to be added to the SRS.</summary>
    public const string Sale24 = "MSG-SALE-24";

    /// <summary>Not in the SRS list of 27/10: a sale or a disposal would take more kg of a product off a harvest lot than the lot holds (owner decision of 29/11/2026: the weighed kg are the truth); to be added to the SRS.</summary>
    public const string Sale25 = "MSG-SALE-25";

    /// <summary>Not in the SRS list of 27/10: a walk-in sale paid by transfer is saved only once the money arrived with its invoice code (PM decision of 29/11/2026); to be added to the SRS.</summary>
    public const string Sale26 = "MSG-SALE-26";

    /// <summary>Not in the SRS list of 27/10: the Owner proposed other cages, another price per kg or another pickup date for a purchase request, to the trader (owner decisions of 29/11/2026); to be added to the SRS.</summary>
    public const string Sale27 = "MSG-SALE-27";

    /// <summary>Not in the SRS list of 27/10: the trader agreed to the proposed terms, to the Owner (owner decision of 29/11/2026); to be added to the SRS.</summary>
    public const string Sale28 = "MSG-SALE-28";

    /// <summary>Not in the SRS list of 27/10: the trader refused the proposed terms and the request is cancelled, to the Owner (owner decision of 29/11/2026); to be added to the SRS.</summary>
    public const string Sale29 = "MSG-SALE-29";

    /// <summary>Not in the SRS list of 27/10: the trader answered the proposed terms with other terms, to the Owner (owner decisions of 29/11/2026); to be added to the SRS.</summary>
    public const string Sale30 = "MSG-SALE-30";

    public const string Claim01 = "MSG-CLAIM-01";
    public const string Claim02 = "MSG-CLAIM-02";
    public const string Claim03 = "MSG-CLAIM-03";
    public const string Claim04 = "MSG-CLAIM-04";
    public const string Claim05 = "MSG-CLAIM-05";
    public const string Claim06 = "MSG-CLAIM-06";
    public const string Claim07 = "MSG-CLAIM-07";
    public const string Claim08 = "MSG-CLAIM-08";

    public const string Cash01 = "MSG-CASH-01";
    public const string Cash02 = "MSG-CASH-02";

    /// <summary>Not in the SRS list of 27/10: the bank, number or holder name of the receiving account cannot change while it is chosen (owner decision of 30/11/2026); to be added to the SRS.</summary>
    public const string Cash03 = "MSG-CASH-03";

    public const string Input01 = "MSG-INPUT-01";
    public const string Input02 = "MSG-INPUT-02";

    public const string Customer01 = "MSG-CUSTOMER-01";

    public const string Order01 = "MSG-ORDER-01";
    public const string Order02 = "MSG-ORDER-02";
    public const string Order03 = "MSG-ORDER-03";
    public const string Order04 = "MSG-ORDER-04";
    public const string Order05 = "MSG-ORDER-05";
    public const string Order06 = "MSG-ORDER-06";
    public const string Order07 = "MSG-ORDER-07";

    public const string Plan01 = "MSG-PLAN-01";
    public const string Plan02 = "MSG-PLAN-02";
    public const string Plan03 = "MSG-PLAN-03";
    public const string Plan04 = "MSG-PLAN-04";
    public const string Plan05 = "MSG-PLAN-05";
    public const string Plan06 = "MSG-PLAN-06";
    public const string Plan07 = "MSG-PLAN-07";
    public const string Plan08 = "MSG-PLAN-08";

    /// <summary>
    /// SRS 27/10 codes for situations that had no message before, so they name no legacy code: MSG-ACCOUNT-01, the
    /// account is linked to the existing customer profile; MSG-ACCOUNT-22, the record of a notification or of an audit
    /// event no longer exists (ACCOUNT-08 and ACCOUNT-10 are new in OMTS-216); MSG-PURCHASE-01/07/08, the purchase receipt
    /// notifications and the advance warning, and MSG-PURCHASE-10, the Owner's correction (OMTS-218 P2); MSG-PURCHASE-04/05/06,
    /// the transaction notification and the two payment confirmations (OMTS-218 P3); MSG-PURCHASE-02, the confirmation of the
    /// Owner's approval of a return (OMTS-218 P4); MSG-LABOR-01 and MSG-LABOR-02, the approval of a new employee and the
    /// reminder to lock a staff account, MSG-LABOR-04, the pay period lock (OMTS-227); MSG-LABOR-08/09/17/18/19, the login code of the employee app and the refusals around it (LABOR-03, LABOR-06); MSG-SALE-04 and MSG-SALE-05, the merge of customer profiles (SALE-04 is
    /// new); MSG-DEBT-01 and MSG-DEBT-02, the receiving bank account (DEBT-01); MSG-GEN-11, MSG-SALE-01, MSG-SALE-02 and
    /// MSG-SALE-03, the purchase requests (new in PR S4); MSG-CYCLE-01/02/03, the seeding questions and the notice (CYCLE-02);
    /// MSG-CYCLE-04, a cultivation log to review (CYCLE-04); MSG-CYCLE-08, MSG-HARVEST-01/03, the reminder to close a cycle,
    /// the harvest notice and the lowered days (HARVEST-01 and HARVEST-03 are new in PR H1a); MSG-CYCLE-05/06/07, the close of a
    /// cycle, its summary notice and the early close (CYCLE-06 is new in PR C5); MSG-TRACE-03/04, a lane left with no seed lot and the
    /// Owner's agreement to a correction (TRACE-03 is new in PR T2); MSG-SALE-06/08/10/11/12, the sales invoice: its success text, the
    /// Owner's notice and the three questions at the port (SALE-05 is new in PR 6a); MSG-SALE-07/15/16, the QR question at the end of the sale, the
    /// invoice message to the trader and the invoice not sent (SALE-06 is new in PR 6b); MSG-HARVEST-05, the warning the day before a harvest lot
    /// closes by itself (GFR-05, new in PR H2); MSG-HARVEST-04, the yield report holds lots still for sale (HARVEST-04 is new in PR H3); MSG-TRACE-01, a harvest lot that cannot be published yet (TRACE-01 is new in PR T1a); MSG-DEBT-03/04/05/06, the Owner's notice of a transaction of the Accountant, the payment above the debt, the bank
    /// reference already recorded and the money paid back above the money owed back (DEBT-02 is new in PR 8b); MSG-TRACE-02, missing data in the trace of a harvest lot (TRACE-02 is new in PR T1b); MSG-ORIGIN-01/02/03/04, the withdrawn lot, no lot to show, the unknown QR code and the
    /// cancelled invoice on the public provenance page (ORIGIN-01 is new in PR O1); MSG-TRACE-05/06, the withdrawal notice
    /// to a trader and a withdrawal with no trader to notify (TRACE-04 is new in PR T3);
    /// MSG-SALE-13/14, VietQR without a receiving bank account and the question before Stop sale (the VietQR sale is new in PR 7);
    /// MSG-SALE-17/18/19/20/21/22/23, the correction and the cancellation of a sales invoice: money owed back and its notice, the profile of a walk-in buyer, the sales return that blocks them, the
    /// total of a walk-in invoice, the cancellation notice and the question on cash collected (SALE-07 and SALE-08 are new in PR 10);
    /// MSG-CLAIM-01/02/03, the new quality claim, its response and a claim that cannot be accepted (CLAIM-01 and CLAIM-02 are new in PR 12);
    /// MSG-CASH-01/02/03, the cash book refusals: the VietQR account and the system voucher types are protected, and the details of the receiving account cannot change;
    /// MSG-INPUT-01/02, the input issue refusals: an item or seed lot would go below zero, and the system issue types are protected;
    /// MSG-CUSTOMER-01, an invoice that leaves a debt for a customer over the debt limit while the settings do not allow more debt;
    /// MSG-ORDER-01/02/03/04/05/06, the order of goods (DH): an order with an invoice cannot be cancelled, a purchase request already made into an order, a quantity below what was delivered, the notice to the trader that the request became an order, an order that cannot be invoiced any more, and an invoice whose customer or zone is not the order's;
    /// MSG-PLAN-01/02/03/04/05/06/07, the harvest plan (KHT): a lane outside the plan, a lane already in another open plan, a line that already has its lot, a plan that cannot be cancelled, the notices that a plan was handed over and that lanes will not be harvested, and a plan with no sales order.
    /// MSG-CLAIM-04/05/06 and MSG-HARVEST-02, the Owner's agreement to a sales return, its notice, the warning before cancelling one, and the question on the lot of oysters thrown away (CLAIM-03).
    /// MSG-CLAIM-07/08, the exchange after a quality claim is accepted (BF-05.1, decision of 01/12/2026): the trader's move to the Owners, and the Owner's answer to a price cut to the trader.
    /// </summary>
    public static readonly IReadOnlySet<string> NewWithoutLegacyCode = new HashSet<string>(StringComparer.Ordinal)
    {
        Account01, Account22, Cycle01, Cycle02, Cycle03, Cycle04, Cycle05, Cycle06, Cycle07, Cycle08, Harvest01, Harvest02, Harvest03, Harvest04, Harvest05, Harvest06, Harvest07, Trace01, Trace02, Trace03, Trace04, Trace05, Trace06,
        Origin01, Origin02, Origin03, Origin04, Origin05, Gen11, Purchase01, Purchase02, Purchase04, Purchase05, Purchase06, Purchase07, Purchase08, Purchase10, Purchase11, Labor01, Labor02, Labor04, Labor06, Labor07, Labor12, Labor13, Labor14, Labor16, Labor22, Labor23, Labor25, Labor26, Sale01, Sale02, Sale03, Sale04, Sale05, Sale06, Sale07, Sale08, Sale10, Sale11, Sale12, Sale13, Sale14, Sale15, Sale16, Debt01, Debt02, Debt03, Debt04, Debt05, Debt06, Water02, Water04, Claim01, Claim02, Claim03, Claim04, Claim05, Claim06, Claim07, Claim08, Cash01, Cash02, Cash03, Input01, Input02, Customer01, Sale17, Sale18, Sale19, Sale20, Sale21, Sale22, Sale23, Sale24, Sale25, Sale26, Sale27, Sale28, Sale29, Sale30, Labor08, Labor09, Labor17, Labor18, Labor19, Order01, Order02, Order03, Order04, Order05, Order06, Order07, Plan01, Plan02, Plan03, Plan04, Plan05, Plan06, Plan07, Plan08, Labor37,
    };

    /// <summary>
    /// Codes of the old list. Most are only sent as <c>legacyCode</c> next to the new code, for one release.
    /// <see cref="KeptAsCode"/> lists those still sent as <c>code</c>.
    /// </summary>
    public static class Legacy
    {
        // Existing Mini App linking and work messages have no equivalent in the SRS catalogue.
        public const string ZaloTokenInvalid = "ZALO_TOKEN_INVALID";
        public const string ZaloPhoneTokenInvalid = "ZALO_PHONE_TOKEN_INVALID";
        public const string ZaloPhoneNotFound = "ZALO_PHONE_NOT_FOUND";
        public const string ZaloApprovalPending = "ZALO_APPROVAL_PENDING";
        public const string ZaloRequestRejected = "ZALO_REQUEST_REJECTED";
        public const string ZaloAccountExists = "ZALO_ACCOUNT_EXISTS";
        public const string ZaloPhoneUnsupported = "ZALO_PHONE_UNSUPPORTED";
        public const string ZaloAlreadyLinked = "ZALO_ALREADY_LINKED";
        public const string ZaloNotLinked = "ZALO_NOT_LINKED";
        public const string ZaloDeviceRevoked = "ZALO_DEVICE_REVOKED";
        public const string MiniAppNotification = "MINI_APP_NOTIFICATION";

        public const string Msg01 = "MSG01";
        public const string Msg02 = "MSG02";
        public const string Msg03 = "MSG03";
        public const string Msg04 = "MSG04";
        public const string Msg05 = "MSG05";
        public const string Msg06 = "MSG06";
        public const string Msg08 = "MSG08";
        public const string Msg09 = "MSG09";
        public const string Msg10 = "MSG10";
        public const string Msg11 = "MSG11";
        public const string Msg12 = "MSG12";
        public const string Msg13 = "MSG13";
        public const string Msg14 = "MSG14";
        public const string Msg15 = "MSG15";
        public const string Msg16 = "MSG16";
        public const string Msg17 = "MSG17";
        public const string Msg18 = "MSG18";
        public const string Msg19 = "MSG19";
        public const string Msg20 = "MSG20";
        public const string Msg22 = "MSG22";
        public const string Msg25 = "MSG25";
        public const string Msg26 = "MSG26";
        public const string Msg27 = "MSG27";
        public const string Msg28 = "MSG28";
        public const string Msg57 = "MSG57";
        public const string Msg58 = "MSG58";
        public const string Msg59 = "MSG59";
        public const string Msg61 = "MSG61";
        public const string Msg62 = "MSG62";
        public const string Msg67 = "MSG67";
        public const string Msg68 = "MSG68";
        public const string Msg69 = "MSG69";

        public const string NotFound = "NOT_FOUND";
        public const string TooManyRequests = "TOO_MANY_REQUESTS";
        public const string UnexpectedError = "UNEXPECTED_ERROR";
        public const string PasswordChangeRequired = "PASSWORD_CHANGE_REQUIRED";
        public const string LicenseReplaced = "LICENSE_REPLACED";
        public const string OcrBusy = "OCR_BUSY";

        /// <summary>
        /// Old codes still sent as <c>code</c>, because the SRS 27/10 catalogue has no message for the situation yet,
        /// or because the rule that sends them is replaced by a later PR of OMTS-216:
        /// <list type="bullet">
        /// <item>MSG05: an export file could not be generated, or a stored file could not be read (not an upload).</item>
        /// <item>MSG06: edit conflict (NFR-09, still cited by Part IV).</item>
        /// <item>MSG19: session expired.</item>
        /// <item>MSG58: someone else is editing the record (NFR-13, still cited by Part IV).</item>
        /// <item>NOT_FOUND, TOO_MANY_REQUESTS (per-IP limit), UNEXPECTED_ERROR, PASSWORD_CHANGE_REQUIRED, OCR_BUSY: technical codes.</item>
        /// </list>
        /// </summary>
        public static readonly IReadOnlySet<string> KeptAsCode = new HashSet<string>(StringComparer.Ordinal)
        {
            Msg04, Msg05, Msg06, Msg19, Msg57, Msg58, MiniAppNotification,
            ZaloTokenInvalid, ZaloPhoneTokenInvalid, ZaloPhoneNotFound, ZaloApprovalPending, ZaloRequestRejected, ZaloAccountExists, ZaloPhoneUnsupported, ZaloAlreadyLinked, ZaloNotLinked, ZaloDeviceRevoked,
            NotFound, TooManyRequests, UnexpectedError, PasswordChangeRequired, OcrBusy,
        };
    }
}
