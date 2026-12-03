using OMTS.Application.Common.Interfaces.Messaging;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using static OMTS.Application.Features.Notifications.NotificationPushPolicy;
using static OMTS.Application.Features.Notifications.NotificationRole;

namespace OMTS.Application.Features.Notifications;

/// <summary>
/// The notification types (BR-ACCOUNT-11): each module names the types it sends and their recipients. A module that
/// sends a new type registers it in <see cref="All"/>; the dispatcher refuses a type that is not registered.
/// </summary>
public static class NotificationTypes
{
    public const string WorkAssignment = "WORK_ASSIGNMENT";
    public const string NewOrder = "NEW_ORDER";
    public const string TraceQrSent = "TRACE_QR_SENT";
    public const string TraderAccessRequested = "TRADER_ACCESS_REQUESTED";
    public const string TraderAccessApproved = "TRADER_ACCESS_APPROVED";
    /// <summary>MSG-WATER-03 to the Owner and the Zone Managers of the zone (BR-WATER-05); mandatory.</summary>
    public const string WaterAlert = "WATER_ALERT";

    /// <summary>MSG-WATER-04, the withdrawal of a water alert after a correction or void (BR-WATER-05; WATER-02).</summary>
    public const string WaterAlertWithdrawn = "WATER_ALERT_WITHDRAWN";

    /// <summary>MSG-WATER-06, the reminder to measure the water of a zone (GFR-04).</summary>
    public const string WaterMeasurementOverdue = "WATER_MEASUREMENT_OVERDUE";

    /// <summary>MSG-FARM-01/02, the expiry reminders of zone licenses (GFR-03), to the Cooperative Owner only; mandatory.</summary>
    public const string ZoneLicenseExpiry = "ZONE_LICENSE_EXPIRY";

    /// <summary>
    /// MSG-FARM-01/02, the expiry reminders of cooperative certifications (GFR-03), to the Cooperative Owner only; mandatory.
    /// Its own type, beside the license one: it opens another record (FARM-01, not FARM-03) and its message parameters
    /// name a certification, so each type keeps one parameter shape.
    /// </summary>
    public const string CooperativeCertificationExpiry = "COOPERATIVE_CERTIFICATION_EXPIRY";

    /// <summary>To the Cooperative Owner: a trader asked for an account from the Zalo Mini App.</summary>

    /// <summary>To the trader: the Cooperative Owner approved the request.</summary>

    /// <summary>MSG-LABOR-02, the reminder to lock a staff account after an end of employment: kept, never pushed (BR-LABOR-04).</summary>
    public const string StaffAccountLockReminder = "STAFF_ACCOUNT_LOCK_REMINDER";

    /// <summary>
    /// MSG-LABOR-08, the login code of the employee app, to the account that issued it (LABOR-03 step 4, BR-LABOR-02): a normal type,
    /// kept in the list and pushed unless turned off, and never sent to the employee.
    /// </summary>
    public const string EmployeeLoginCode = "EMPLOYEE_LOGIN_CODE";
    /// <summary>MSG-LABOR-23, a new employee request, to the Owner (LABOR-10 step 6, BR-LABOR-04); push can be turned off.</summary>
    public const string EmployeeRequestNew = "EMPLOYEE_REQUEST_NEW";

    /// <summary>MSG-SALE-01, a new purchase request, to the Owner (BR-SALE-03); mandatory (BR-ACCOUNT-11).</summary>
    public const string PurchaseRequestNew = "PURCHASE_REQUEST_NEW";

    /// <summary>MSG-SALE-02, a trader cancelled a purchase request, to the Owner (BR-SALE-03).</summary>
    public const string PurchaseRequestCancelled = "PURCHASE_REQUEST_CANCELLED";

    /// <summary>MSG-SALE-03, the response to a purchase request, to the trader account (BR-SALE-03).</summary>
    public const string PurchaseRequestResponse = "PURCHASE_REQUEST_RESPONSE";

    /// <summary>MSG-SALE-27, the Owner proposed other terms for a purchase request, to the trader account (owner decision of 29/11/2026).</summary>
    public const string PurchaseRequestProposal = "PURCHASE_REQUEST_PROPOSAL";

    /// <summary>MSG-SALE-28 or MSG-SALE-29, the trader agreed to or refused the proposed terms, to the Owner (owner decision of 29/11/2026).</summary>
    public const string PurchaseRequestProposalAnswered = "PURCHASE_REQUEST_PROPOSAL_ANSWERED";

    /// <summary>MSG-SALE-30, the trader answered the proposed terms with other terms, to the Owner (owner decisions of 29/11/2026).</summary>
    public const string PurchaseRequestCountered = "PURCHASE_REQUEST_COUNTERED";

    /// <summary>MSG-CYCLE-02, the seeding of a raft is finished, to the Cooperative Owner to review it (CYCLE-02.1); once per cycle.</summary>
    public const string CycleSeedingCompleted = "CYCLE_SEEDING_COMPLETED";

    /// <summary>MSG-HARVEST-01, a recorded harvest, to the Cooperative Owner to review (BF-03 step 7); not on a correction. BR-ACCOUNT-11 does not list it as mandatory.</summary>
    public const string HarvestLotRecorded = "HARVEST_LOT_RECORDED";

    /// <summary>A lane of a raft reported damaged (decision of 12/11/2026), to the Cooperative Owner unless the Owner did it.</summary>
    public const string LaneDamaged = "LANE_DAMAGED";

    /// <summary>A lane of a raft put out of service (decision of 12/11/2026), to the Cooperative Owner unless the Owner did it.</summary>
    public const string LaneOutOfService = "LANE_OUT_OF_SERVICE";

    /// <summary>The seeded or harvested percentage of a lane changed by hand by a Zone Manager (decision of 12/11/2026), to the Cooperative Owner unless the Owner did it; the generic message code stands in for the SRS.</summary>
    public const string LaneProgressChanged = "LANE_PROGRESS_CHANGED";

    /// <summary>A nursery batch started, edited, cancelled, completed or corrected by a Zone Manager (decision of 12/11/2026), to the Cooperative Owner unless the Owner did it; the generic message code stands in for the SRS.</summary>
    public const string NurseryRecorded = "NURSERY_RECORDED";

    /// <summary>MSG-HARVEST-05, a lot for sale the next daily close check closes, to the Zone Managers of the zone or else the Owner (GFR-05); once per close date. BR-ACCOUNT-11 does not list it as mandatory.</summary>
    public const string HarvestLotAutoCloseWarning = "HARVEST_LOT_AUTO_CLOSE_WARNING";

    /// <summary>MSG-CYCLE-08, every seeded lane is Harvested, to the Zone Managers of the zone or else the Owner (BR-CYCLE-07); mandatory.</summary>
    public const string CycleCloseReminder = "CYCLE_CLOSE_REMINDER";

    /// <summary>MSG-CYCLE-06, the summary of a closed cycle with the figures of the close day, to the Cooperative Owner (CYCLE-06 step 6). BR-ACCOUNT-11 does not list it as mandatory.</summary>
    public const string CycleClosed = "CYCLE_CLOSED";

    /// <summary>MSG-PURCHASE-01, the new purchase receipt, to the Owner when a receipt is completed (BR-PURCHASE-05); push can be turned off.</summary>
    public const string PurchaseReceiptCompleted = "PURCHASE_RECEIPT_COMPLETED";

    /// <summary>MSG-PURCHASE-08, a receipt cancellation after which the supplier debt is below zero, to the Accountant and the Owner (BR-PURCHASE-05).</summary>
    public const string PurchaseReceiptCancelledPaidInAdvance = "PURCHASE_RECEIPT_CANCELLED_ADVANCE";

    /// <summary>MSG-PURCHASE-04, a supplier payment, money paid back or a cancelled payment, to the Owner (BR-PURCHASE-05); mandatory.</summary>
    public const string SupplierTransaction = "SUPPLIER_TRANSACTION";

    /// <summary>The SMS of supplier payment transactions reached 80 % of the daily budget, to the Owner, once a day (PM decision of 17/11/2026); in the app, no SMS.</summary>
    public const string SupplierSmsBudget = "SUPPLIER_SMS_BUDGET";
    /// <summary>MSG-CYCLE-04, a new cultivation log to review, to the Cooperative Owner (CYCLE-04); not on a correction.</summary>
    public const string CultivationLogRecorded = "CULTIVATION_LOG_RECORDED";

    /// <summary>MSG-SALE-08, a new sales invoice, to the Cooperative Owner, also for the Owner's own sale (BR-SALE-03). BR-ACCOUNT-11 does not list it as mandatory.</summary>
    public const string SaleCompleted = "SALE_COMPLETED";

    /// <summary>MSG-SALE-24, the system stopped a sale at the end of the day because its VietQR transfer did not arrive, to the seller and the Owner (PM decision of 17/11/2026); in the app.</summary>
    public const string PendingSaleStopped = "PENDING_SALE_STOPPED";

    /// <summary>
    /// MSG-DEBT-03, a customer payment, money paid back or a cancellation saved in DEBT-02, or one list of confirmations, to the Owner, also for the Owner's own action
    /// (BR-DEBT-06); mandatory (BR-ACCOUNT-11).
    /// </summary>
    public const string CustomerPaymentTransaction = "CUSTOMER_PAYMENT_TRANSACTION";

    /// <summary>MSG-TRACE-05, the withdrawal of the origin information of a lot the trader bought, to the trader account (TRACE-04.1, BR-TRACE-07); not mandatory (BR-ACCOUNT-11).</summary>
    public const string ProvenanceWithdrawn = "PROVENANCE_WITHDRAWN";

    /// <summary>MSG-SALE-18, a correction or a cancellation of a sales invoice leaves the customer debt below zero, to the Accountant and the Owner (BR-SALE-03); not mandatory.</summary>
    public const string CustomerMoneyOwedBack = "CUSTOMER_MONEY_OWED_BACK";

    /// <summary>MSG-CLAIM-01, a new quality claim, to the Cooperative Owner (BR-CLAIM-01); not mandatory (BR-CLAIM-01 says so).</summary>
    public const string QualityClaimNew = "QUALITY_CLAIM_NEW";

    /// <summary>MSG-CLAIM-02, the response to a quality claim, to the trader account (BR-CLAIM-02); also sent by SMS or Zalo OA.</summary>
    public const string QualityClaimResponse = "QUALITY_CLAIM_RESPONSE";

    /// <summary>MSG-CLAIM-07, the trader's move on an accepted claim (a return chosen, a price cut asked for, agreed or declined), to the Cooperative Owner (BF-05.1); not mandatory.</summary>
    public const string QualityClaimTraderAnswer = "QUALITY_CLAIM_TRADER_ANSWER";

    /// <summary>MSG-CLAIM-08, the Owner's answer to the price cut the trader asked for, to the trader account (BF-05.1); in the app only, the SMS went with the acceptance.</summary>
    public const string QualityClaimCooperativeAnswer = "QUALITY_CLAIM_COOPERATIVE_ANSWER";

    /// <summary>MSG-PLAN-05, a harvest plan handed to the Zone Managers of its zone, or to the Owners when the zone has none; not mandatory.</summary>
    public const string HarvestPlanAssigned = "HARVEST_PLAN_ASSIGNED";

    /// <summary>MSG-PLAN-06, lanes of a harvest plan a Zone Manager will not harvest ("Không thu"), with the reason, to the Owners (not to an Owner who did it); not mandatory.</summary>
    public const string HarvestPlanLanesSkipped = "HARVEST_PLAN_LANES_SKIPPED";

    /// <summary>A Zone Manager handed a harvest plan over ("Bàn giao"). No longer sent (the step is gone); old notices of this type still open.</summary>
    public const string HarvestPlanHandedOver = "HARVEST_PLAN_HANDED_OVER";

    /// <summary>An employee was invited to a work-day plan and has until the deadline to answer; to the employee, who answers in the Mini App (<c>api/me/work-day-invitations</c>) or by phone.</summary>
    public const string WorkDayPlanInvited = "WORK_DAY_PLAN_INVITED";

    /// <summary>An invitation to a work-day plan did not succeed (the plan became full or was locked, or the answer came too late); to the employee. Opens the invitations in the Mini App.</summary>
    public const string WorkDayPlanUnsuccessful = "WORK_DAY_PLAN_UNSUCCESSFUL";

    /// <summary>A work-day plan the employee is on changed: cancelled, the employee taken off, a new day, time or place, locked ("Đã chốt") or opened again; to the employee. Opens the invitations in the Mini App.</summary>
    public const string WorkDayPlanChanged = "WORK_DAY_PLAN_CHANGED";

    /// <summary>The work order of a locked plan ("Lệnh làm việc"): the Owner locked a plan another person is in charge of; to that person, with the job, the place, the start and the crew. Opens the plan.</summary>
    public const string WorkDayPlanOrder = "WORK_DAY_PLAN_ORDER";

    /// <summary>Zalo refused the credentials of the Official Account that sends ZNS and they could not be renewed: the invitations of work-day plans are no longer rung to phones; to the Owners, once until it works again.</summary>
    public const string ZnsAuthFailed = "ZALO_ZNS_AUTH_FAILED";

    /// <summary>An employee got an account because Zalo was linked with the phone number of their profile; to the Owners.</summary>
    public const string EmployeeAccountCreatedViaZalo = "EMPLOYEE_ACCOUNT_CREATED_VIA_ZALO";

    /// <summary>The staffing of a work-day plan moved: it is full, short again, or invitations expired with people still missing; to the person in charge. Opens the plan.</summary>
    public const string WorkDayPlanStaffing = "WORK_DAY_PLAN_STAFFING";

    /// <summary>MSG-CLAIM-05, a new sales return, to the Cooperative Owner (BR-CLAIM-03); to the Accountant the same message goes as <see cref="CustomerMoneyOwedBack"/>, only when money is owed back.</summary>
    public const string SalesReturnRecorded = "SALES_RETURN_RECORDED";

    /// <summary>
    /// The cooperative completed the weighing of a lot of a trader, and so sent it: to the trader account, who agrees or reports the cages weighed wrong (owner decision of 02/12/2026). A ready
    /// Vietnamese sentence (no SRS code yet). Opens the trader's weighing sheet.
    /// </summary>
    public const string HarvestWeighingSent = "HARVEST_WEIGHING_SENT";

    /// <summary>The trader reported cages of the weighing as weighed wrong: to the Owners and the staff who weigh in the lot's zone. Opens the weighing sheet.</summary>
    public const string HarvestWeighingDisputed = "HARVEST_WEIGHING_DISPUTED";

    /// <summary>The trader agreed to the weighing: to the Owners and the staff who weigh in the lot's zone. Opens the weighing sheet.</summary>
    public const string HarvestWeighingAgreed = "HARVEST_WEIGHING_AGREED";

    /// <summary>The Owner closed a weighing sheet, on the trader's behalf with the reason: to its trader. Opens the weighing sheet.</summary>
    public const string HarvestWeighingClosed = "HARVEST_WEIGHING_CLOSED";

    /// <summary>The Owner reopened a closed weighing sheet, with the reason: to its trader. Opens the weighing sheet.</summary>
    public const string HarvestWeighingReopened = "HARVEST_WEIGHING_REOPENED";

    public static readonly IReadOnlyList<NotificationTypeDefinition> All =
    [
        new("WORK_ASSIGNMENT", "work assignment", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new("NEW_ORDER", "new order", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new("TRACE_QR_SENT", "trace qr sent", NeverPush, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        new("WORK_PLAN_STAFF_RESPONDED", "work plan staff responded", Default, [ZoneManager], NotificationOpenAccess.InZone(PermissionFunctions.WorkAssignments, PermissionAction.View)),
        new("PURCHASE_SHIFT_INVITED", "purchase shift invited", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new("PURCHASE_SHIFT_ASSIGNED", "purchase shift assigned", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new("PURCHASE_SHIFT_RESPONDED", "purchase shift responded", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new("PURCHASE_SHIFT_CLOSED", "purchase shift closed", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new("PURCHASE_SHIFT_CONFIRMED", "purchase shift confirmed", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new("EMPLOYEE_LEAVE_REQUESTED", "employee leave requested", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new("EMPLOYEE_LEAVE_REVIEWED", "employee leave reviewed", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new("PURCHASE_REQUEST_RESPONDED", "purchase request responded", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        new(WaterAlert, "Water alert", AlwaysPush, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.WaterMeasurements, PermissionAction.View),
            NotificationSmsRule.MessageTextTo(CooperativeOwner, ZoneManager)),
        // The withdrawal is part of the mandatory water alert: BR-ACCOUNT-11 names WATER-02, which sends it (gap Q21).
        new(WaterAlertWithdrawn, "Water alert withdrawn", AlwaysPush, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.WaterMeasurements, PermissionAction.View),
            NotificationSmsRule.MessageTextTo(CooperativeOwner, ZoneManager)),
        // Opens Record water measurement (WATER-01) with the zone chosen (GFR-04).
        new(WaterMeasurementOverdue, "Water measurement reminder", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.WaterMeasurements, PermissionAction.Create)),
        new(ZoneLicenseExpiry, "Zone license expiry reminder", AlwaysPush, [CooperativeOwner], NotificationOpenAccess.OwnerOnly,
            NotificationSmsRule.MessageTextTo(CooperativeOwner)),
        new(CooperativeCertificationExpiry, "Cooperative certification expiry reminder", AlwaysPush, [CooperativeOwner], NotificationOpenAccess.OwnerOnly,
            NotificationSmsRule.MessageTextTo(CooperativeOwner)),
        new(StaffAccountLockReminder, "Reminder to lock a staff account", NeverPush, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        // Issued by the Owner or a Zone Manager of the employee (BR-LABOR-02); the row opens nothing (the code is in its text).
        new(EmployeeLoginCode, "Employee login code", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.LaborWorkers, PermissionAction.Edit)),
        // Opens Review employee request (LABOR-05.1).
        new(EmployeeRequestNew, "New employee request", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        // Opens Respond to purchase request (SALE-03.2).
        new(PurchaseRequestNew, "New purchase request", AlwaysPush, [CooperativeOwner], NotificationOpenAccess.OwnerOnly,
            NotificationSmsRule.MessageTextTo(CooperativeOwner)),
        new(PurchaseRequestCancelled, "Purchase request cancelled", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        // Opens Track purchases (SALE-10.2), for the trader the request belongs to now.
        new(PurchaseRequestResponse, "Response to a purchase request", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        // Opens the request in Track purchases, where the trader agrees or refuses.
        new(PurchaseRequestProposal, "Proposed terms for a purchase request", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        // Opens Respond to purchase request: after an agreement the Owner plans the harvest.
        new(PurchaseRequestProposalAnswered, "Answer to proposed terms", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        // Opens Respond to purchase request: the Owner answers the trader's terms.
        new(PurchaseRequestCountered, "Other terms from the trader", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new(CycleSeedingCompleted, "Seeding finished", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View)),
        new(HarvestLotRecorded, "New harvest lot", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.Harvests, PermissionAction.View)),
        // Open the raft with its lanes, where the repair or the out-of-service is recorded.
        new(LaneDamaged, "Lane damaged", Default, [CooperativeOwner], NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View)),
        new(LaneOutOfService, "Lane out of service", Default, [CooperativeOwner], NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View)),
        new(LaneProgressChanged, "Lane progress changed", Default, [CooperativeOwner], NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View)),
        // Opens the nursery batch (ươm giống), in its zone.
        new(NurseryRecorded, "Nursery recorded", Default, [CooperativeOwner], NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View)),
        // Opens the lot, where it can be closed by hand (HARVEST-02).
        new(HarvestLotAutoCloseWarning, "Harvest lot closing automatically", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.Harvests, PermissionAction.View)),
        // Mandatory (BR-ACCOUNT-11), so it has an SMS: to the Owner only, as decided for every type but the water alert (OMTS-216, 03/11).
        new(CycleCloseReminder, "Reminder to close a cultivation cycle", AlwaysPush, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View),
            NotificationSmsRule.MessageTextTo(CooperativeOwner)),
        // Opens the progress view of the closed cycle on its close date (CYCLE-05.2).
        new(CycleClosed, "Cultivation cycle closed", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.CultivationCycles, PermissionAction.View)),
        // Opening a purchase receipt follows the role only, whatever its zone (BR-FARM-08). Only the transaction of the
        // Accountant (MSG-PURCHASE-04, PURCHASE-05) is mandatory in FE-08 (BR-ACCOUNT-11).
        new(PurchaseReceiptCompleted, "New purchase receipt", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.PurchaseReceipts, PermissionAction.View)),
        new(PurchaseReceiptCancelledPaidInAdvance, "Supplier paid in advance after a receipt cancellation", Default, [CooperativeOwner, Accountant],
            NotificationOpenAccess.InZone(PermissionFunctions.PurchaseReceipts, PermissionAction.View)),
        new(SupplierTransaction, "Supplier payment transaction", AlwaysPush, [CooperativeOwner], NotificationOpenAccess.OwnerOnly,
            NotificationSmsRule.MoneyToOwner("amount")),
        new(SupplierSmsBudget, "Supplier payment SMS budget of the day", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new(CultivationLogRecorded, "New cultivation log", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.CultivationLogs, PermissionAction.View)),
        // Opens the invoice (SALE-09), in the zone of the invoice (BR-SALE-08).
        new(SaleCompleted, "New sale", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.SalesInvoices, PermissionAction.View)),
        // Goes to the person who sold (a Zone Manager or the Owner) and the Owner; it opens nothing: the sale was never saved as an invoice.
        new(PendingSaleStopped, "Sale stopped at the end of the day", Default, [CooperativeOwner, ZoneManager], NotificationOpenAccess.OwnerOnly),
        // Customer payments have no zone (BR-FARM-08); a money type, so its SMS carries the code and the amount only. A list of confirmations and cancellations shows the
        // total confirmed and the total cancelled apart in the SMS (PM answer 12/11/2026), the amount of the push and the list staying their sum.
        new(CustomerPaymentTransaction, "Customer payment transaction", AlwaysPush, [CooperativeOwner], NotificationOpenAccess.OwnerOnly,
            NotificationSmsRule.MoneyToOwnerSplit("amount", "confirmed_amount", "cancelled_amount")),
        // Opens nothing: the trader is asked to call the cooperative, and the list row has no related record (a lot is not the trader's record).
        new(ProvenanceWithdrawn, "Origin information withdrawn", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        // Opens the plan; a Zone Manager holds the right to view the plans handed to its zones.
        new(HarvestPlanAssigned, "Harvest plan assigned", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.HarvestPlans, PermissionAction.View)),
        new(HarvestPlanLanesSkipped, "Harvest plan lanes left out", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.HarvestPlans, PermissionAction.View)),
        new(HarvestPlanHandedOver, "Harvest plan handed over", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.HarvestPlans, PermissionAction.View)),
        new(WorkDayPlanInvited, "Work-day plan invited", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new(WorkDayPlanOrder, "Work-day plan order", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.WorkAssignments, PermissionAction.View)),
        new(ZnsAuthFailed, "Zalo ZNS sign-in failed", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new(EmployeeAccountCreatedViaZalo, "Employee account created through Zalo", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new(WorkDayPlanUnsuccessful, "Work-day plan invitation unsuccessful", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new(WorkDayPlanChanged, "Work-day plan changed", Default, [Employee], NotificationOpenAccess.EmployeeOfTheRecord),
        new(WorkDayPlanStaffing, "Work-day plan staffing", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.WorkAssignments, PermissionAction.View)),
        // Opens the invoice (SALE-09); the money is paid back in DEBT-02.
        new(CustomerMoneyOwedBack, "Money owed back to a customer", Default, [CooperativeOwner, Accountant],
            NotificationOpenAccess.InZone(PermissionFunctions.SalesInvoices, PermissionAction.View)),
        // A trader asked for an account from the Zalo Mini App, and the Owner's approval (ACS-01, decision of 28/10/2026).
        new(TraderAccessRequested, "Trader access requested", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new(TraderAccessApproved, "Trader access approved", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        new(QualityClaimNew, "New quality claim", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        // Opens the claim (CLAIM-02 response), for the trader the claim belongs to now.
        new(QualityClaimResponse, "Response to your quality claim", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        // BF-05.1: open the claim; the trader's move goes to the Owner, the Owner's answer to a price cut to the trader.
        new(QualityClaimTraderAnswer, "Trader answer on a quality claim", Default, [CooperativeOwner], NotificationOpenAccess.OwnerOnly),
        new(QualityClaimCooperativeAnswer, "Cooperative answer on your quality claim", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        // Opens the invoice (SALE-09), which shows the return.
        new(SalesReturnRecorded, "New sales return", Default, [CooperativeOwner],
            NotificationOpenAccess.InZone(PermissionFunctions.SalesInvoices, PermissionAction.View)),
        // The weighing sent back and forth between the cooperative and the trader (owner decision of 02/12/2026): each opens the weighing sheet of the lot.
        new(HarvestWeighingSent, "Weighing sent to the trader", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        new(HarvestWeighingDisputed, "Trader reported wrong cages", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.Harvests, PermissionAction.View)),
        new(HarvestWeighingClosed, "Weighing closed", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        new(HarvestWeighingReopened, "Weighing reopened", Default, [Trader], NotificationOpenAccess.TraderOfTheRecord),
        new(HarvestWeighingAgreed, "Trader agreed to the weighing", Default, [CooperativeOwner, ZoneManager],
            NotificationOpenAccess.InZone(PermissionFunctions.Harvests, PermissionAction.View)),
    ];

    private static readonly Dictionary<string, NotificationTypeDefinition> ByCode = All.ToDictionary(t => t.Code, StringComparer.Ordinal);

    /// <summary>The registered type, or null.</summary>
    public static NotificationTypeDefinition? Find(string? code) => code is null ? null : ByCode.GetValueOrDefault(code);

    /// <summary>The types a person holding <paramref name="roles"/> can receive and that are offered in the preferences.</summary>
    public static IReadOnlyList<NotificationTypeDefinition> OfferedTo(IReadOnlySet<NotificationRole> roles) =>
        All.Where(t => t.PushPolicy != NeverPush && t.Roles.Any(roles.Contains)).ToList();
    private static readonly Dictionary<string, string> CategoryByType = new()
    {
        [WaterAlert] = NotificationCategories.WaterAlerts,
        [WaterMeasurementOverdue] = NotificationCategories.DeadlineReminders,
        [ZoneLicenseExpiry] = NotificationCategories.DeadlineReminders,
        [WorkAssignment] = NotificationCategories.Work,
        ["WORK_PLAN_STAFF_RESPONDED"] = NotificationCategories.Work,
        [WorkDayPlanInvited] = NotificationCategories.Work,
        [WorkDayPlanUnsuccessful] = NotificationCategories.Work,
        [WorkDayPlanOrder] = NotificationCategories.Work,
        [ZnsAuthFailed] = NotificationCategories.Work,
        [EmployeeAccountCreatedViaZalo] = NotificationCategories.Work,
        [WorkDayPlanChanged] = NotificationCategories.Work,
        [WorkDayPlanStaffing] = NotificationCategories.Work,
        ["PURCHASE_SHIFT_INVITED"] = NotificationCategories.Work,
        ["PURCHASE_SHIFT_ASSIGNED"] = NotificationCategories.Work,
        ["PURCHASE_SHIFT_RESPONDED"] = NotificationCategories.Work,
        ["PURCHASE_SHIFT_CLOSED"] = NotificationCategories.Work,
        ["PURCHASE_SHIFT_CONFIRMED"] = NotificationCategories.Work,
        ["EMPLOYEE_LEAVE_REQUESTED"] = NotificationCategories.Work,
        ["EMPLOYEE_LEAVE_REVIEWED"] = NotificationCategories.Work,
        [NewOrder] = NotificationCategories.Orders,
        ["PURCHASE_REQUEST_RESPONDED"] = NotificationCategories.Orders,
        ["PURCHASE_REQUEST_CANCELLED"] = NotificationCategories.Orders,
        [TraceQrSent] = NotificationCategories.TraceabilityQrSent,
        [TraderAccessRequested] = NotificationCategories.Work,
        [TraderAccessApproved] = NotificationCategories.Work,
    };

    /// <summary>Preference category of a type; an unknown type is its own category.</summary>
    public static string CategoryOf(string type) => CategoryByType.GetValueOrDefault(type, type);
}
