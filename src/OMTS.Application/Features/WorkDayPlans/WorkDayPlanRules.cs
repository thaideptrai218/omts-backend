using OMTS.Application.Features.Workforce;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>What changed when a plan was settled: its status before and after, and the invitations that ended because the plan became full.</summary>
public sealed record WorkDayPlanSettlement(WorkDayPlanStatus From, WorkDayPlanStatus To, IReadOnlyList<WorkDayPlanMember> Unsuccessful)
{
    public bool BecameReady => From == WorkDayPlanStatus.Staffing && To == WorkDayPlanStatus.Ready;
    public bool BecameShort => From == WorkDayPlanStatus.Ready && To == WorkDayPlanStatus.Staffing;
}

/// <summary>The answer to an employee who replied to an invitation.</summary>
public enum WorkDayAnswer
{
    /// <summary>The answer was taken: Accepted or Declined.</summary>
    Taken,

    /// <summary>The plan was already full, over, or the deadline had passed: the invitation is Unsuccessful.</summary>
    TooLate,

    /// <summary>The invitation was answered or ended already; nothing changed.</summary>
    NotPending,
}

/// <summary>The rules of a work-day plan as pure functions on the entities, so they are unit tested and every endpoint gives one answer.</summary>
public static class WorkDayPlanRules
{
    public const int MinRequiredPeople = 1;
    public const int MaxRequiredPeople = 500;
    public const int MaxReasonLength = 500;
    public const int MaxNoteLength = 500;
    public const int MaxPeoplePerRequest = 200;
    public const int MaxPayeeLength = 200;
    public const int DefaultDeadlineMinutes = 30;

    /// <summary>The minutes an invitation may wait for its answer, chosen per send.</summary>
    public static readonly IReadOnlyList<int> DeadlineChoices = [15, 30, 60];

    public static bool ValidRequiredPeople(int? value) => value is >= MinRequiredPeople and <= MaxRequiredPeople;

    /// <summary>A job type that is field work: the one of a kind of work-day plan (its <see cref="JobType.PlanKind"/>), whatever its name.</summary>
    public static bool IsFieldJob(JobType? jobType) => jobType?.PlanKind is not null;

    /// <summary>
    /// What a Nursery plan does. A plan made before the action existed reads as Start when it has no batch and Care when it has one (the data move of the same rule); null for any other kind.
    /// </summary>
    public static NurseryPlanAction? ActionOf(WorkDayPlan plan) =>
        plan.Kind != WorkDayPlanKind.Nursery ? null : plan.NurseryAction ?? (plan.NurseryBatchId is null ? NurseryPlanAction.Start : NurseryPlanAction.Care);

    /// <summary>
    /// A plan is completed by hand only when no record can complete it: the care of a running nursery batch and any other job. Seeding, harvest and the Start and Complete actions of the nursery complete when their
    /// record is saved; work that did not happen is cancelled with a reason.
    /// </summary>
    public static bool AllowsManualComplete(WorkDayPlan plan) => plan.Kind == WorkDayPlanKind.Other || ActionOf(plan) == NurseryPlanAction.Care || plan.Kind == WorkDayPlanKind.Harvest && plan.HarvestPlanLineId is null;

    /// <summary>The job types a plan of kind Other can use: the ones that are not one of the three field jobs.</summary>
    public static bool UsableForOther(JobType job) => !IsFieldJob(job);

    /// <summary>The people on the plan who work: the confirmed members and the people hired outside. The person in charge does not count.</summary>
    public static int Present(WorkDayPlan plan) => plan.Members.Count(m => m.IsConfirmed) + plan.OutsiderHires.Sum(h => h.People);

    public static int Missing(WorkDayPlan plan) => Math.Max(0, plan.RequiredPeople - Present(plan));

    /// <summary>Staffing can change until the plan is over.</summary>
    public static bool Open(WorkDayPlanStatus status) => status is WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready or WorkDayPlanStatus.Locked or WorkDayPlanStatus.InProgress;

    /// <summary>The plan has all the people it needs, whatever its status.</summary>
    public static bool IsFull(WorkDayPlan plan) => Present(plan) >= plan.RequiredPeople;

    /// <summary>The plan is Ready, locked or running: it has its team (or the person in charge accepted the team it has) and may start (or has started) its work.</summary>
    public static bool IsStaffed(WorkDayPlanStatus status) => status is WorkDayPlanStatus.Ready or WorkDayPlanStatus.Locked or WorkDayPlanStatus.InProgress or WorkDayPlanStatus.Completed;

    /// <summary>The team is fixed or the work has started: the attendance code and the hand-over of a harvest plan need it.</summary>
    public static bool IsLockedOrRunning(WorkDayPlanStatus status) => status is WorkDayPlanStatus.Locked or WorkDayPlanStatus.InProgress;

    /// <summary>People can still be invited or confirmed: the plan is open and not locked (a locked plan is opened again first).</summary>
    public static bool AcceptsPeople(WorkDayPlanStatus status) => Open(status) && status != WorkDayPlanStatus.Locked;

    /// <summary>The person in charge may lock the plan before the work starts: Staffing or Ready, even when short (which the caller confirms).</summary>
    public static bool CanLock(WorkDayPlanStatus status) => status is WorkDayPlanStatus.Staffing or WorkDayPlanStatus.Ready;

    /// <summary>
    /// Locks the plan: pending invitations end as Unsuccessful (returned, for the notice). The status becomes Locked whatever the people (a short plan may be locked). Nothing is saved.
    /// </summary>
    public static IReadOnlyList<WorkDayPlanMember> Lock(WorkDayPlan plan, DateTimeOffset now)
    {
        var ended = plan.Members.Where(m => m.State == WorkDayMemberState.Invited).ToList();
        foreach (var member in ended)
        {
            member.State = WorkDayMemberState.Unsuccessful;
            member.RespondedAt = now;
        }

        plan.Status = WorkDayPlanStatus.Locked;
        return ended;
    }

    /// <summary>Opens a locked plan again: Ready when it is full, else Staffing. Nothing is saved.</summary>
    public static void Unlock(WorkDayPlan plan) => plan.Status = IsFull(plan) ? WorkDayPlanStatus.Ready : WorkDayPlanStatus.Staffing;

    /// <summary>
    /// Whether the planned times of two plans overlap. A plan with no start time is taken as the whole day, one with no end as running to the end of its day, so two plans are only said to be apart when both
    /// have times that do not touch. Plans of different days never overlap, and neither does a completed or cancelled plan: its people are free again.
    /// </summary>
    public static bool Overlaps(WorkDayPlan a, WorkDayPlan b)
    {
        if (a.WorkDate != b.WorkDate || IsOver(a) || IsOver(b))
        {
            return false;
        }

        if (a.StartsAt is not { } aStart || b.StartsAt is not { } bStart)
        {
            return true;
        }

        var aEnd = a.ExpectedEndAt ?? DateTimeOffset.MaxValue;
        var bEnd = b.ExpectedEndAt ?? DateTimeOffset.MaxValue;
        return aStart < bEnd && bStart < aEnd;
    }

    public static bool IsOver(WorkDayPlan plan) => plan.Status is WorkDayPlanStatus.Completed or WorkDayPlanStatus.Cancelled;

    /// <summary>The deadline an invitation may have: the wanted time, never after the plan starts.</summary>
    public static DateTimeOffset EffectiveDeadline(WorkDayPlan plan, DateTimeOffset wanted) =>
        plan.StartsAt is { } start && wanted > start ? start : wanted;

    /// <summary>
    /// Brings the status in line with the people: Staffing becomes Ready when the present people reach the number needed, and Ready goes back to Staffing when they no longer do (a removal or a raised
    /// number). A plan that is running does not go back. Once the plan is full the invitations still waiting end as Unsuccessful. Nothing else changes.
    /// </summary>
    public static WorkDayPlanSettlement Settle(WorkDayPlan plan, DateTimeOffset now)
    {
        var from = plan.Status;
        if (!Open(from))
        {
            return new WorkDayPlanSettlement(from, from, []);
        }

        var full = IsFull(plan);
        var to = from switch
        {
            WorkDayPlanStatus.Staffing when full => WorkDayPlanStatus.Ready,
            WorkDayPlanStatus.Ready when !full => WorkDayPlanStatus.Staffing,
            _ => from,
        };
        plan.Status = to;

        var ended = new List<WorkDayPlanMember>();
        if (full)
        {
            foreach (var member in plan.Members.Where(m => m.State == WorkDayMemberState.Invited))
            {
                member.State = WorkDayMemberState.Unsuccessful;
                member.RespondedAt = now;
                ended.Add(member);
            }
        }

        return new WorkDayPlanSettlement(from, to, ended);
    }

    /// <summary>
    /// An employee answers an invitation. Yes: an invitation waiting, declined or expired becomes Accepted when the plan is Staffing or Ready, not full and the deadline has not passed (a person who declined may change to yes
    /// until then); otherwise it becomes Unsuccessful, whatever its earlier state. No: a pending invitation becomes Declined with the optional reason, or Unsuccessful when it could no longer be taken. A no to an
    /// invitation that is not pending, and any answer to one that is answered for good (Accepted, ConfirmedOnBehalf, Unsuccessful), changes nothing.
    /// </summary>
    public static WorkDayAnswer Answer(WorkDayPlan plan, WorkDayPlanMember member, bool accept, string? reason, DateTimeOffset now)
    {
        var mayAnswerYes = member.State is WorkDayMemberState.Invited or WorkDayMemberState.Declined or WorkDayMemberState.Expired;
        if (!(accept ? mayAnswerYes : member.State == WorkDayMemberState.Invited))
        {
            return WorkDayAnswer.NotPending;
        }

        member.RespondedAt = now;
        if (!CanAnswer(plan, member, now))
        {
            member.State = WorkDayMemberState.Unsuccessful;
            return WorkDayAnswer.TooLate;
        }

        member.State = accept ? WorkDayMemberState.Accepted : WorkDayMemberState.Declined;
        member.Reason = accept ? null : reason;
        return WorkDayAnswer.Taken;
    }

    /// <summary>
    /// A yes would be taken: the invitation is waiting or declined, the plan is open and not locked and not full, and the deadline has not passed. An expired invitation can no longer be answered yes.
    /// </summary>
    public static bool CanAnswer(WorkDayPlan plan, WorkDayPlanMember member, DateTimeOffset now) =>
        member.State is WorkDayMemberState.Invited or WorkDayMemberState.Declined && AcceptsPeople(plan.Status) && !IsFull(plan) && !(member.Deadline is { } deadline && now > deadline);

    /// <summary>Invitations past their deadline end as Expired; returns the members changed.</summary>
    public static IReadOnlyList<WorkDayPlanMember> ExpireOverdue(WorkDayPlan plan, DateTimeOffset now)
    {
        var overdue = plan.Members.Where(m => m.State == WorkDayMemberState.Invited && m.Deadline is { } d && d <= now).ToList();
        foreach (var member in overdue)
        {
            member.State = WorkDayMemberState.Expired;
            member.RespondedAt = now;
        }

        return overdue;
    }

    /// <summary>A person may be invited again after an earlier invitation ended without them working.</summary>
    public static bool CanInviteAgain(WorkDayMemberState state) =>
        state is WorkDayMemberState.Declined or WorkDayMemberState.Expired or WorkDayMemberState.Unsuccessful;

    /// <summary>The Owner or the Zone Manager confirms for a person whose invitation is pending or has ended without them working.</summary>
    public static bool CanConfirmOnBehalf(WorkDayMemberState state) => state != WorkDayMemberState.Accepted && state != WorkDayMemberState.ConfirmedOnBehalf;

    /// <summary>The plan is open and still lacks people. A locked or running plan can be short: that is a warning, never a block.</summary>
    public static bool IsShort(WorkDayPlan plan) => Open(plan.Status) && Missing(plan) > 0;

    /// <summary>"Thiếu n người" for a plan that is open and short; null when it has all its people (or is over).</summary>
    public static string? ShortWarning(WorkDayPlan plan) => IsShort(plan) ? $"Thiếu {Missing(plan)} người" : null;

    /// <summary>
    /// The plan of a harvest line follows the line: Completed when the line is done (its lot recorded or every lane left out), open again (Staffing or Ready by its people) when the line is open again.
    /// Returns whether the plan changed.
    /// </summary>
    public static bool FollowHarvestLine(WorkDayPlan plan, bool lineDone, DateTimeOffset now)
    {
        if (lineDone && Open(plan.Status))
        {
            plan.Status = WorkDayPlanStatus.Completed;
            plan.CompletedAt = now;
            return true;
        }

        if (!lineDone && plan.Status == WorkDayPlanStatus.Completed)
        {
            plan.Status = WorkDayPlanStatus.Staffing;
            plan.CompletedAt = null;
            Settle(plan, now);
            return true;
        }

        return false;
    }

    /// <summary>The work of the plan is done: Completed, stamped with the time.</summary>
    public static void MarkCompleted(WorkDayPlan plan, DateTimeOffset now)
    {
        plan.Status = WorkDayPlanStatus.Completed;
        plan.CompletedAt = now;
    }

    /// <summary>The Vietnamese name of a status, for messages.</summary>
    public static string StatusName(WorkDayPlanStatus status) => status switch
    {
        WorkDayPlanStatus.Staffing => "Chưa đủ người",
        WorkDayPlanStatus.Ready => "Đủ người",
        WorkDayPlanStatus.Locked => "Đã chốt",
        WorkDayPlanStatus.InProgress => "Đang làm",
        WorkDayPlanStatus.Completed => "Hoàn thành",
        _ => "Đã hủy",
    };
}
