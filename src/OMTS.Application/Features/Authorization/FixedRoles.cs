using OMTS.Application.Features.Authorization.Models;
using OMTS.Domain.Enums;
using static OMTS.Application.Features.Authorization.Models.PermissionAction;
using static OMTS.Application.Features.Authorization.PermissionFunctions;

namespace OMTS.Application.Features.Authorization;

/// <summary>What a fixed role holds on one function: exactly these actions.</summary>
public sealed record FixedRolePermission(string FunctionCode, IReadOnlyList<PermissionAction> Actions);

/// <summary>A fixed staff role: its <see cref="Code"/> is the unique code of its row in the Roles table.</summary>
public sealed record FixedRole(StaffRole Role, string Code, string Name, string Description, IReadOnlyList<FixedRolePermission> Permissions)
{
    /// <summary>The permissions in the shape the permission checks use.</summary>
    public IReadOnlyList<GrantedPermission> GrantedPermissions { get; } =
        Permissions.Select(p => GrantedPermission.Of(p.FunctionCode, p.Actions)).ToList();
}

/// <summary>
/// The fixed roles and their permissions, the matrix of SRS 27/10/2026 §I.4.4 (BR-FARM-07): roles are not created,
/// edited or discontinued in OMTS, so this static matrix is the only source of what a zone–role pair allows. A pair
/// opens its role's functions in its zone (or every zone for All zones); functions on records with no zone follow the
/// role only (<see cref="FunctionDefinition.CooperativeWide"/>, BR-FARM-08). The Cooperative Owner role is not here:
/// the Owner has every right, including the Owner-only actions no role holds (FARM-06 dashboard tiles, responding to
/// purchase requests and quality claims, correcting and cancelling sales invoices, withdrawing provenance).
/// </summary>
public static class FixedRoles
{
    public const string ZoneManagerCode = "ZONE_MANAGER";
    public const string AccountantCode = "ACCOUNTANT";
    public const string EmployeeCode = "EMPLOYEE";

    /// <summary>
    /// Field work in the assigned zones: cultivation, water, harvest, provenance, purchasing of seed and inputs, and workforce. Selling is not the Zone Manager's
    /// (owner decision of 20/11/2026, reversing 27/10 and 02/11): no orders, invoices, returns, customers, quality claims or purchase requests.
    /// </summary>
    public static readonly FixedRole ZoneManager = new(
        StaffRole.ZoneManager,
        ZoneManagerCode,
        "Zone Manager",
        "Field work in the assigned zones: cultivation, water, harvest, provenance, purchasing of seed and inputs, and workforce (work assignment and attendance of the zone). Selling is the Owner's.",
        [
            Full(CultivationCycles), Full(CultivationLogs), Full(WaterMeasurements), Full(Harvests), Full(HarvestLots),
            Full(LotTracing), Full(Provenance), Full(PurchaseReceipts),
            // Owner decision of 25/11/2026, corrected 26/11/2026: the Zone Manager holds PURCHASE_RECEIPTS in full in every zone (shared warehouse, no zone limit) but only reads the suppliers (master data is the Owner's) and does not pay them (the Accountant's).
            new(Suppliers, [View]),
            // The Zone Manager only reads the employee list of its zones, without the personal and bank details (SRS §4.4, owner decision of 09/12/2026); keeping profiles and files is the Cooperative Owner's.
            new(LaborWorkers, [View]),
            Full(WorkAssignments), Full(Attendance),
            Full(InputIssues),
            Full(ProductDisposals),
            // The plans handed to its zones: it harvests from them with HARVESTS and leaves lanes out, but never makes or changes a plan.
            new(HarvestPlans, [View]),
        ]);

    /// <summary>Office work, usually granted at All zones; views and exports sales invoices and purchase receipts, views lot traces.</summary>
    public static readonly FixedRole Accountant = new(
        StaffRole.Accountant,
        AccountantCode,
        "Accountant",
        "Customer payments, money paid back and debts, supplier payments and debts, the cash book, pay rates, payroll, suppliers, purchase receipts, input issues and sales reports, and a view of the farming records; usually granted at All zones.",
        [
            Full(CustomerPayments), Full(CustomerDebts), Full(SupplierPayments), Full(PayRules), Full(SalesReports), Full(CashBookOperations), Full(CashBookSettings),
            // Owner decision of 26/11/2026 (reversing 19/11, Q2): the Accountant prepares and edits payroll sheets and pays wages (View, Create, Edit, Export). Finalizing and cancelling a sheet stay the Owner's.
            new(Payroll, [View, Create, Edit, Export]),
            // Owner decision of 26/11/2026 (tester round 1, BUG-74): the Accountant reads the farming records of every zone it is granted (zones, rafts, cycles, logs, harvests, water) but never works them.
            new(CultivationCycles, [View]), new(CultivationLogs, [View]), new(WaterMeasurements, [View]), new(Harvests, [View]), new(HarvestLots, [View]),
            // The accounting side of purchasing is the Accountant's in full: suppliers, receipts and input issues (owner decision of 26/11/2026).
            Full(PurchaseReceipts), Full(Suppliers), Full(InputIssues),
            // The employee list is read to match a payslip or a wage voucher to a person; no personal or bank data (it is shown only to those who maintain the employee) and no editing.
            new(LaborWorkers, [View]),
            // Input issues are the Accountant's in full (above); input item disposals stay with it as before.
            Full(InputDisposals),
            // The Accountant views and exports the product disposals of every zone it is granted; recording one is the Zone Manager's or the Owner's.
            new(ProductDisposals, [View, Export]),
            // The Accountant reads and exports the orders, whose advances it confirms as customer payments.
            new(SalesOrders, [View, Export]),
            // SALE-09: the Accountant also prints and exports the invoice list and one invoice (PM answer 12/11/2026, OMTS-224 [5.1]); creating, correcting and cancelling stay with the Zone Manager and the Owner.
            new(SalesInvoices, [View, Export]),
            // TRACE-02 is R for the Accountant: the trace result is viewed, not exported (TRACE-02.2 is the Zone Manager's).
            new(LotTracing, [View]),
            // Customers are looked up, added and kept up to date by the Accountant too (the customer screen holds their debts and payments); no delete.
            new(Customers, [View, Create, Edit, Export]),
        ]);

    /// <summary>
    /// The field employee (owner decision of 25/11/2026): every seasonal worker gets a login account holding this role at All zones. It opens no
    /// business function of the matrix (an employee is not zone-bound and sees only the own work, the one of the employee profile linked to the account);
    /// the pair exists so that the account may sign in (a staff account without an Effective pair cannot, MSG-ACCOUNT-07).
    /// </summary>
    public static readonly FixedRole Employee = new(
        StaffRole.Employee,
        EmployeeCode,
        "Employee",
        "A field employee (seasonal worker): signs in and works on the own assignments, attendance and requests; holds no function of the staff matrix.",
        []);

    public static readonly IReadOnlyList<FixedRole> All = [ZoneManager, Accountant, Employee];

    /// <summary>
    /// The codes of the fixed roles. A role row with any other code (an Owner-made role kept by the FixedRoles migration
    /// with a placeholder code) is not a role: its pairs give no access, no login and no zone (persistence filters on this).
    /// </summary>
    public static readonly IReadOnlyList<string> Codes = [ZoneManagerCode, AccountantCode, EmployeeCode];

    public static FixedRole Of(StaffRole role) => All.Single(r => r.Role == role);

    /// <summary>The fixed role with this code (case-insensitive), or null.</summary>
    public static FixedRole? FindByCode(string? code) =>
        All.FirstOrDefault(r => string.Equals(r.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    private static FixedRolePermission Full(string functionCode) =>
        new(functionCode, Find(functionCode)?.SupportedActions ?? throw new InvalidOperationException($"Unknown function '{functionCode}'."));
}
