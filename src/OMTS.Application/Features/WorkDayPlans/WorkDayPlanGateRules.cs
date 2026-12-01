using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The rules of the two gates of the work-day plans, as pure functions so they are unit tested and every endpoint gives one answer. A field job (Thu hoạch, Ươm, Treo giống) is checked in only when its assignment belongs to a plan
/// that is not cancelled, and a harvest lot, seeding session or nursery batch is recorded only from a plan of the same kind and place that is not over. A plan short of people never blocks either (owner decision of
/// 01/12/2026): the screens warn and the person in charge is told. Every refusal is 409 MSG-GEN-09 with a <c>reasonCode</c>.
/// </summary>
public static class WorkDayPlanGateRules
{
    /// <summary>The work has no work-day plan: the assignment has none, or the record was sent without one.</summary>
    public const string PlanRequired = "PLAN_REQUIRED";

    /// <summary>The plan is not of the kind or the place of the record (or is a care day, which makes no batch).</summary>
    public const string PlanMismatch = "PLAN_MISMATCH";

    /// <summary>The plan is not locked yet ("Đã chốt"): the attendance code and the scan need a locked or running plan. A plan short of people is never refused for that alone.</summary>
    public const string PlanNotLocked = "PLAN_NOT_LOCKED";

    /// <summary>The plan is Completed or Cancelled.</summary>
    public const string PlanClosed = "PLAN_CLOSED";

    /// <summary>A manual "complete" of a plan that completes by its record (everything except the care of a nursery batch).</summary>
    public const string PlanRecordRequired = "PLAN_RECORD_REQUIRED";

    /// <summary>The record is made before the work date of its plan.</summary>
    public const string PlanNotRunning = "PLAN_NOT_RUNNING";

    /// <summary>A job type that is field work: the one of each kind of work-day plan (<see cref="JobType.PlanKind"/>).</summary>
    public static bool IsFieldJob(JobType? jobType) => WorkDayPlanRules.IsFieldJob(jobType);

    /// <summary>
    /// The check-in of the person of <paramref name="current"/> (their latest job period of the day). Work that is not a field job is never refused. <paramref name="plan"/> is the plan the assignment belongs to
    /// (null when it has none).
    /// </summary>
    public static AppError? CheckIn(WorkAssignment current, WorkDayPlan? plan)
    {
        if (!IsFieldJob(current.JobType))
        {
            return null;
        }

        var who = current.Employee?.FullName ?? "Nhân viên";
        var place = current.Raft?.Code ?? current.Zone?.Code;
        var where = place is null ? string.Empty : $" tại {place}";
        if (plan is null)
        {
            return Refused(
                $"{who} có việc{where} nhưng chưa thuộc kế hoạch ngày làm nào nên chưa thể chấm công. Hãy đưa {who} vào một kế hoạch ngày làm trước.", PlanRequired,
                new Dictionary<string, object?> { ["employeeId"] = current.EmployeeId });
        }

        return plan.Status switch
        {
            WorkDayPlanStatus.Cancelled => Refused(
                $"Kế hoạch {plan.Code} đã hủy nên không thể chấm công cho kế hoạch này.", PlanClosed,
                new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id, ["employeeId"] = current.EmployeeId }),
            _ => null,
        };
    }

    /// <summary>
    /// The plan a record is saved from: of the kind of the record and at its place (the raft; the zone alone for a nursery batch). A plan short of people is allowed; a plan that is over is always refused. A nursery
    /// plan for a care day of a running batch makes no batch. With <paramref name="today"/> given (the cooperative's date, as the attendance gate reads it), a plan still Staffing or Ready whose work date is today
    /// is refused too (409 PLAN_NOT_LOCKED): work is recorded only from a locked plan. A plan of a past day keeps the old behaviour; one of a later day is answered by <see cref="LockedDate"/> (PLAN_NOT_RUNNING), as locking it would not let anyone record yet.
    /// </summary>
    public static AppError? ForRecord(WorkDayPlan plan, WorkDayPlanKind kind, Guid zoneId, Guid? raftId, NurseryPlanAction? nurseryAction = null, DateOnly? today = null)
    {
        var details = new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id };
        if (plan.Kind != kind)
        {
            return Refused($"Kế hoạch {plan.Code} là kế hoạch {KindName(plan.Kind)}, không phải kế hoạch {KindName(kind)}.", PlanMismatch, details);
        }

        if (plan.ZoneId != zoneId || plan.RaftId != raftId)
        {
            return Refused($"Kế hoạch {plan.Code} không phải của nơi làm việc này (bè hoặc khu vực khác).", PlanMismatch, details);
        }

        if (kind == WorkDayPlanKind.Nursery && WorkDayPlanRules.ActionOf(plan) is { } actual && actual != (nurseryAction ?? NurseryPlanAction.Start))
        {
            return Refused(WrongNurseryAction(plan, actual, nurseryAction ?? NurseryPlanAction.Start), PlanMismatch, details);
        }

        return plan.Status switch
        {
            WorkDayPlanStatus.Completed or WorkDayPlanStatus.Cancelled => Refused(
                $"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể ghi nhận thêm.", PlanClosed, details),
            WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready when today is { } day && plan.WorkDate == day => NotLocked(plan),
            _ => null,
        };
    }

    private static string WrongNurseryAction(WorkDayPlan plan, NurseryPlanAction actual, NurseryPlanAction wanted)
    {
        var done = actual switch
        {
            NurseryPlanAction.Start => "bắt đầu mẻ ươm mới",
            NurseryPlanAction.Care => "chăm sóc một đợt ươm đang chạy",
            _ => "hoàn tất một đợt ươm",
        };
        var needed = wanted switch
        {
            NurseryPlanAction.Start => "bắt đầu mẻ ươm mới",
            NurseryPlanAction.Care => "chăm sóc đợt ươm",
            _ => "hoàn tất ươm",
        };
        return $"Kế hoạch {plan.Code} là kế hoạch {done}, không dùng để {needed}. Hãy chọn kế hoạch {needed}.";
    }

    /// <summary>The batch a nursery completion is recorded on must be the batch the plan completes (409 PLAN_MISMATCH).</summary>
    public static AppError? NurseryCompletionBatch(WorkDayPlan plan, Guid batchId, string batchCode)
    {
        if (plan.NurseryBatchId == batchId)
        {
            return null;
        }

        return Refused(
            $"Kế hoạch {plan.Code} hoàn tất đợt ươm {plan.NurseryBatch?.Code ?? "đã chọn"}, không phải đợt ươm {batchCode}.", PlanMismatch,
            new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id, ["nurseryBatchId"] = plan.NurseryBatchId });
    }

    /// <summary>
    /// The day of a record made from a plan is the work date of the plan: a day left out becomes it, another day is refused (409 PLAN_MISMATCH), and a plan whose day has not come cannot be recorded yet (409 PLAN_NOT_RUNNING).
    /// </summary>
    public static (DateOnly Date, AppError? Error) LockedDate(WorkDayPlan plan, DateOnly? sent, DateOnly today)
    {
        var details = new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id };
        if (sent is { } day && day != plan.WorkDate)
        {
            return (plan.WorkDate, Refused($"Ngày ghi nhận phải là ngày làm của kế hoạch {plan.Code} ({plan.WorkDate:dd/MM/yyyy}), không phải {day:dd/MM/yyyy}.", PlanMismatch, details));
        }

        return plan.WorkDate > today
            ? (plan.WorkDate, Refused($"Kế hoạch {plan.Code} làm vào ngày {plan.WorkDate:dd/MM/yyyy}, chưa đến ngày nên chưa thể ghi nhận.", PlanNotRunning, details))
            : (plan.WorkDate, null);
    }

    /// <summary>The person in charge of a record made from a plan is the one of the plan: one left out becomes it, another is refused (409 PLAN_MISMATCH).</summary>
    public static (Guid ResponsibleId, AppError? Error) LockedResponsible(WorkDayPlan plan, Guid? sent) =>
        sent is { } id && id != plan.ResponsibleAccountId
            ? (plan.ResponsibleAccountId, Refused($"Người phụ trách của bản ghi phải là người phụ trách kế hoạch {plan.Code}.", PlanMismatch, new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id }))
            : (plan.ResponsibleAccountId, null);

    /// <summary>The seed lot of a record made from a plan is the one of the plan (the lot of its source batch, or its source seed lot): a lot sent that is another is refused (409 PLAN_MISMATCH).</summary>
    public static AppError? LockedSeedLot(WorkDayPlan plan, Guid? planLotId, Guid? sentLotId) =>
        sentLotId is { } sent && planLotId is { } wanted && sent != wanted
            ? Refused($"Giống của bản ghi phải là giống của kế hoạch {plan.Code}, không chọn giống khác.", PlanMismatch, new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id })
            : null;

    /// <summary>
    /// 409 PLAN_NOT_LOCKED: the plan is not locked ("Đã chốt") yet, so nothing may start it (a check-in, a crew start, a time on the attendance sheet, a scan) and its attendance code stays shut. <c>planId</c>
    /// and <c>planCode</c> let the screen offer "Chốt lịch ngay".
    /// </summary>
    public static AppError NotLocked(WorkDayPlan plan) => Refused(
        $"Kế hoạch {plan.Code} chưa chốt lịch. Hãy chốt lịch trước.", PlanNotLocked, new Dictionary<string, object?> { ["planId"] = plan.Id, ["planCode"] = plan.Code });

    /// <summary>The refusal of a manual "complete": 409 PLAN_RECORD_REQUIRED for every plan but the care of a nursery batch; null when the plan may be completed by hand.</summary>
    public static AppError? ManualCompleteRefusal(WorkDayPlan plan) => WorkDayPlanRules.AllowsManualComplete(plan) ? null : RecordRequired(plan);

    /// <summary>409 PLAN_RECORD_REQUIRED: the plan completes when its record is saved, so there is no manual "complete".</summary>
    public static AppError RecordRequired(WorkDayPlan plan)
    {
        var what = plan.Kind switch
        {
            WorkDayPlanKind.Harvest => "khi ghi nhận lô thu hoạch của dòng kế hoạch thu hoạch",
            WorkDayPlanKind.Seeding => "khi ghi nhận phiên thả giống",
            _ => WorkDayPlanRules.ActionOf(plan) == NurseryPlanAction.Complete ? "khi ghi số sống sót để hoàn tất đợt ươm" : "khi bắt đầu mẻ ươm từ kế hoạch",
        };
        return Refused(
            $"Kế hoạch {plan.Code} hoàn thành {what}, không hoàn thành thủ công. Nếu việc không diễn ra, hãy hủy kế hoạch và ghi lý do.", PlanRecordRequired,
            new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id });
    }

    /// <summary>The quantity of a session recorded from a plan: the one the client sent, else the quantity the plan expects.</summary>
    public static decimal? SessionQuantity(WorkDayPlan? plan, decimal? sent) => sent ?? plan?.ExpectedQuantity;

    /// <summary>A harvest lot names a plan that is not the plan of the line it is recorded from.</summary>
    public static AppError NotThePlanOfLine(HarvestPlanLine line, Guid askedPlanId) => Refused(
        $"Kế hoạch ngày làm đã chọn không phải của dòng bè {line.Raft.Code} trong kế hoạch thu hoạch. Ghi nhận thu hoạch dùng kế hoạch ngày làm của chính dòng đó.", PlanMismatch,
        new Dictionary<string, object?> { ["workDayPlanId"] = askedPlanId });

    /// <summary>The record is sent without a plan while the plan is required.</summary>
    public static AppError NoPlan(WorkDayPlanKind kind) => Refused(
        $"Cần kế hoạch ngày làm {KindName(kind)}. Hãy tạo kế hoạch, mời đủ người rồi ghi nhận từ kế hoạch đó.", PlanRequired);

    /// <summary>A field job is assigned outside a plan while the plans are required: such an assignment could never check in.</summary>
    public static AppError AssignmentNeedsPlan(string jobName) => Refused(
        $"Việc {jobName} chỉ được phân công trong kế hoạch ngày làm, vì người làm chưa thuộc kế hoạch thì không chấm công được. Hãy mời người vào một kế hoạch ngày làm.", PlanRequired,
        new Dictionary<string, object?> { ["jobName"] = jobName });

    /// <summary>The confirmed people of the plan that have an assignment: the crew of a record made from it.</summary>
    public static IReadOnlyList<Employee> CrewOf(WorkDayPlan plan) => plan.Members
        .Where(m => m.IsConfirmed && m.WorkAssignmentId is not null)
        .Select(m => m.Employee)
        .DistinctBy(e => e.Id)
        .OrderBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    public static string KindName(WorkDayPlanKind kind) => kind switch
    {
        WorkDayPlanKind.Harvest => "thu hoạch",
        WorkDayPlanKind.Nursery => "ươm giống",
        WorkDayPlanKind.Other => "việc khác",
        _ => "thả giống",
    };

    private static AppError Refused(string text, string reasonCode, IReadOnlyDictionary<string, object?>? details = null)
    {
        var all = new Dictionary<string, object?>(details ?? new Dictionary<string, object?>()) { ["reasonCode"] = reasonCode };
        return AppError.Conflict(UserMessages.WorkPlanRefused(text), all);
    }
}
