using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>Who is in charge of the plan of a harvest plan line (a Zone Manager of the raft's zone or an Owner).</summary>
public interface IHarvestResponsibleLookup
{
    Task<Guid?> ResponsibleForHarvestAsync(Guid zoneId, HarvestPlanExecutor executor, Guid? callerId, CancellationToken cancellationToken);
}

/// <summary>
/// Who may do what with the work-day plans. The Owner acts on every zone. A Zone Manager (WORK_ASSIGNMENTS in the zone) sees and staffs the plans of its zones: it invites, confirms on behalf, takes people off and adds
/// outsiders, and makes, changes and cancels the nursery and seeding plans of its zones. A harvest plan comes only from a line of a harvest plan, so only the Owner changes it, and a Zone Manager sees it only once the
/// harvest plan was handed to the Zone Managers (never when the Owner harvests it himself).
/// </summary>
public sealed class WorkDayPlanAccess(WorkPlanAccessService workPlanAccess, IWorkDayPlanRepository plans, IAccountRepository accounts, IZoneRecipientQuery recipients) : IHarvestResponsibleLookup
{
    public Task<AccountAccess?> CurrentAsync(CancellationToken cancellationToken) => workPlanAccess.CurrentAsync(cancellationToken);

    /// <summary>The Accountant (anyone who reads payroll) reads every plan and the lines hired outside, to pay them; it changes nothing.</summary>
    public static bool ReadsAsAccountant(AccountAccess who) => who.Allows(PermissionFunctions.Payroll, PermissionAction.View, PermissionScope.NoZone, null);

    /// <summary>The caller reads plans: the Owner, the Accountant, or a Zone Manager with WORK_ASSIGNMENTS View in some zone.</summary>
    public static bool MayRead(AccountAccess who) =>
        who.IsCooperativeOwner || ReadsAsAccountant(who) || !who.PermittedZonesFor(PermissionFunctions.WorkAssignments, PermissionAction.View).IsEmpty;

    /// <summary>The caller reads the plans of a day for the "invite into a plan" picker: those who staff in some zone, and the Accountant (read only).</summary>
    public static bool MayReadDay(AccountAccess who) =>
        who.IsCooperativeOwner || ReadsAsAccountant(who) || !who.PermittedZonesFor(PermissionFunctions.WorkAssignments, PermissionAction.Create).IsEmpty;

    public static bool MaySee(AccountAccess who, WorkDayPlan plan) =>
        who.IsCooperativeOwner || ReadsAsAccountant(who) || HarvestVisible(plan) && who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.View, PermissionScope.ZoneScoped, plan.ZoneId);

    /// <summary>Invite, confirm, take off and add outsiders.</summary>
    public static bool MayStaff(AccountAccess who, WorkDayPlan plan) =>
        who.IsCooperativeOwner || MaySee(who, plan) && who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, plan.ZoneId);

    /// <summary>
    /// Change, and set the number of people needed: the Owner for any plan, a Zone Manager for a nursery or seeding plan of its zones. A harvest plan made for a purchase
    /// request (owner decision of 29/11/2026) is the Owner's, as the request is.
    /// </summary>
    public static bool MayEdit(AccountAccess who, WorkDayPlan plan) =>
        who.IsCooperativeOwner || plan.Kind != WorkDayPlanKind.Harvest && MaySee(who, plan)
            && who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Edit, PermissionScope.ZoneScoped, plan.ZoneId);

    /// <summary>
    /// Điểm danh (owner decision of 29/11/2026): the person in charge of the plan shows its attendance codes and records a time by hand for one of its people; the Owner
    /// does it for any plan.
    /// </summary>
    public static bool MayTakeAttendance(AccountAccess who, WorkDayPlan plan) => who.IsCooperativeOwner || plan.ResponsibleAccountId == who.AccountId;

    /// <summary>
    /// Attendance is taken on a plan whose team is locked ("Đã chốt") or that has started; not before the person in charge locks it (a plan short of people can be locked), nor once it is completed or cancelled.
    /// </summary>
    public static bool TakesAttendance(WorkDayPlanStatus status) => WorkDayPlanRules.IsLockedOrRunning(status);

    /// <summary>"Chốt lịch" and "Mở lại lịch": the person in charge of the plan, or the Owner.</summary>
    public static bool MayLock(AccountAccess who, WorkDayPlan plan) => MayTakeAttendance(who, plan);

    /// <summary>A plan of a line of a harvest plan is cancelled with its line; a harvest plan made for a purchase request is cancelled by the Owner, or with its request.</summary>
    public static bool MayCancel(AccountAccess who, WorkDayPlan plan) =>
        plan.Kind == WorkDayPlanKind.Harvest
            ? plan.HarvestPlanLineId is null && who.IsCooperativeOwner
            : who.IsCooperativeOwner || MaySee(who, plan) && who.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Delete, PermissionScope.ZoneScoped, plan.ZoneId);

    public static bool MayPayOutsiders(AccountAccess who) => who.Allows(PermissionFunctions.Payroll, PermissionAction.Create, PermissionScope.NoZone, null);

    /// <summary>The plan of a line of a harvest plan that was not confirmed yet is not for a Zone Manager.</summary>
    private static bool HarvestVisible(WorkDayPlan plan) =>
        plan.Kind != WorkDayPlanKind.Harvest || plan.HarvestPlanLine is not { } line
        || line.Plan.AssignedAt is not null;

    /// <summary>
    /// The people who can be in charge of a plan in the zone: the caller, and for the Owner also the Zone Managers who hold WORK_ASSIGNMENTS Create and View in the zone. A Zone Manager plans for itself only.
    /// </summary>
    public async Task<IReadOnlyList<WorkDayPlanResponsible>> ResponsiblesAsync(AccountAccess who, Guid zoneId, CancellationToken cancellationToken)
    {
        var self = await accounts.GetByIdAsync(who.AccountId, cancellationToken);
        var result = new List<WorkDayPlanResponsible> { new(who.AccountId, self?.DisplayName ?? string.Empty, true) };
        if (!who.IsCooperativeOwner)
        {
            return result;
        }

        foreach (var candidate in await ManagersOfZoneAsync(zoneId, cancellationToken))
        {
            if (candidate.Id != who.AccountId)
            {
                result.Add(new(candidate.Id, candidate.DisplayName, false));
            }
        }

        return result;
    }

    /// <summary>The active staff accounts, other than an Owner, that hold WORK_ASSIGNMENTS Create and View in the zone, by name.</summary>
    public async Task<IReadOnlyList<Domain.Entities.Identity.Account>> ManagersOfZoneAsync(Guid zoneId, CancellationToken cancellationToken)
    {
        var managers = new List<Domain.Entities.Identity.Account>();
        foreach (var candidate in await plans.ResponsibleCandidatesAsync(cancellationToken))
        {
            if (await workPlanAccess.AccessOfAsync(candidate.Id, cancellationToken) is { IsCooperativeOwner: false } rights
                && rights.Allows(PermissionFunctions.WorkAssignments, PermissionAction.Create, PermissionScope.ZoneScoped, zoneId)
                && rights.Allows(PermissionFunctions.WorkAssignments, PermissionAction.View, PermissionScope.ZoneScoped, zoneId))
            {
                managers.Add(candidate);
            }
        }

        return managers;
    }

    /// <summary>The account the Owner names to be in charge of a harvest plan line, when it may be: an Owner or a Zone Manager of the zone, and active; otherwise null.</summary>
    public async Task<Domain.Entities.Identity.Account?> InChargeOfHarvestAsync(Guid zoneId, Guid accountId, CancellationToken cancellationToken)
    {
        var allowed = (await recipients.GetCooperativeOwnersAsync(cancellationToken)).Contains(accountId)
            || (await ManagersOfZoneAsync(zoneId, cancellationToken)).Any(m => m.Id == accountId);
        if (!allowed)
        {
            return null;
        }

        var account = await accounts.GetByIdAsync(accountId, cancellationToken);
        return account?.StatusId == StatusIds.Account.Active ? account : null;
    }

    /// <summary>The person in charge of a harvest plan line: a Zone Manager of the raft's zone when the Zone Managers harvest, otherwise (or when the zone has none) an Owner, the caller when it is one.</summary>
    public async Task<Guid?> ResponsibleForHarvestAsync(Guid zoneId, HarvestPlanExecutor executor, Guid? callerId, CancellationToken cancellationToken)
    {
        if (executor == HarvestPlanExecutor.ZoneManager && (await ManagersOfZoneAsync(zoneId, cancellationToken)).FirstOrDefault() is { } manager)
        {
            return manager.Id;
        }

        var owners = await recipients.GetCooperativeOwnersAsync(cancellationToken);
        return callerId is { } id && owners.Contains(id) ? id : owners.Count > 0 ? owners[0] : null;
    }
}
