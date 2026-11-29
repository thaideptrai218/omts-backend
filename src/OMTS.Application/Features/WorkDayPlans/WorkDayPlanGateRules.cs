using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The rules of the two gates of the work-day plans, as pure functions so they are unit tested and every endpoint gives one answer. A field job (Thu hoạch, Ươm, Treo giống) is checked in only when its assignment belongs to a plan
/// that has its people, and a harvest lot, seeding session or nursery batch is recorded only from a plan of the same kind and place that has its people. Every refusal is 409 MSG-GEN-09 with a <c>reasonCode</c>.
/// </summary>
public static class WorkDayPlanGateRules
{
    /// <summary>The work has no work-day plan: the assignment has none, or the record was sent without one.</summary>
    public const string PlanRequired = "PLAN_REQUIRED";

    /// <summary>The plan is not of the kind or the place of the record (or is a care day, which makes no batch).</summary>
    public const string PlanMismatch = "PLAN_MISMATCH";

    /// <summary>The plan is Staffing: it does not have the people it needs yet. The same code as the hand-out ("Giao") of a harvest plan.</summary>
    public const string ShortOfPeople = "PLAN_SHORT_OF_PEOPLE";

    /// <summary>The plan is Completed or Cancelled.</summary>
    public const string PlanClosed = "PLAN_CLOSED";

    /// <summary>A job type that is field work: the three jobs a work-day plan is made for.</summary>
    public static bool IsFieldJob(string? jobName) => WorkDayPlanRules.KindOfJob(jobName) is not null;

    /// <summary>
    /// The check-in of the person of <paramref name="current"/> (their latest job period of the day). Work that is not a field job is never refused. <paramref name="plan"/> is the plan the assignment belongs to
    /// (null when it has none).
    /// </summary>
    public static AppError? CheckIn(WorkAssignment current, WorkDayPlan? plan)
    {
        if (!IsFieldJob(current.JobType?.Name))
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
            WorkDayPlanStatus.Staffing => Refused(
                $"Kế hoạch {plan.Code} chưa đủ người ({WorkDayPlanRules.Present(plan)}/{plan.RequiredPeople}) nên chưa thể chấm công. Hãy mời thêm người cho đủ.", ShortOfPeople,
                new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id, ["employeeId"] = current.EmployeeId }),
            WorkDayPlanStatus.Cancelled => Refused(
                $"Kế hoạch {plan.Code} đã hủy nên không thể chấm công cho kế hoạch này.", PlanClosed,
                new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id, ["employeeId"] = current.EmployeeId }),
            _ => null,
        };
    }

    /// <summary>
    /// The plan a record is saved from: of the kind of the record, at its place (the raft; the zone alone for a nursery batch) and with its people. A plan that is Staffing is refused unless <paramref name="required"/> is
    /// false (the setting that turns the gates off); a plan that is over is always refused. A nursery plan for a care day of a running batch makes no batch.
    /// </summary>
    public static AppError? ForRecord(WorkDayPlan plan, WorkDayPlanKind kind, Guid zoneId, Guid? raftId, bool required)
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

        if (kind == WorkDayPlanKind.Nursery && plan.NurseryBatchId is not null)
        {
            return Refused($"Kế hoạch {plan.Code} là ngày chăm sóc một lô ươm đang chạy nên không tạo lô ươm mới. Hãy chọn kế hoạch ươm giống không gắn lô.", PlanMismatch, details);
        }

        return plan.Status switch
        {
            WorkDayPlanStatus.Staffing when required => Refused(
                $"Kế hoạch {plan.Code} chưa đủ người ({WorkDayPlanRules.Present(plan)}/{plan.RequiredPeople}) nên chưa thể ghi nhận. Hãy mời thêm người cho đủ.", ShortOfPeople, details),
            WorkDayPlanStatus.Completed or WorkDayPlanStatus.Cancelled => Refused(
                $"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể ghi nhận thêm.", PlanClosed, details),
            _ => null,
        };
    }

    /// <summary>
    /// A seeding session takes its seed from the nursery batch of its cycle. When the plan names a source batch, a cycle that draws from another batch (or from none) is refused (409 PLAN_MISMATCH): the session would
    /// use seed the plan did not reserve. A plan with no source batch (made before it existed) accepts any cycle.
    /// </summary>
    public static AppError? SourceBatchMismatch(WorkDayPlan plan, Guid? cycleBatchId)
    {
        if (plan.SourceNurseryBatchId is not { } source || source == cycleBatchId)
        {
            return null;
        }

        return Refused(
            $"Kế hoạch {plan.Code} lấy giống từ đợt ươm {plan.SourceNurseryBatch?.Code ?? "đã chọn"} nhưng vụ nuôi của bè này lấy giống từ đợt ươm khác. Hãy ghi nhận ở vụ nuôi bắt đầu từ đợt ươm của kế hoạch.", PlanMismatch,
            new Dictionary<string, object?> { ["workDayPlanId"] = plan.Id, ["sourceNurseryBatchId"] = source });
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
        _ => "thả giống",
    };

    private static AppError Refused(string text, string reasonCode, IReadOnlyDictionary<string, object?>? details = null)
    {
        var all = new Dictionary<string, object?>(details ?? new Dictionary<string, object?>()) { ["reasonCode"] = reasonCode };
        return AppError.Conflict(UserMessages.WorkPlanRefused(text), all);
    }
}
