using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Employees;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.Workforce;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The people of a work-day plan. The Owner, or the Zone Manager of the plan's zone, invites employees (each with a deadline to answer), confirms for a person with a reason, takes a person off and sets the number of
/// people needed. A confirmed person has the first assignment of the plan's day on its place with the job type of its kind, by the rules of <see cref="WorkAssignmentService"/> (an open pay period, MSG-LABOR-06 for a person on
/// another raft or plan with a move prompt, MSG-LABOR-07 for a person who checked in). Every change settles the status of the plan (<see cref="WorkDayPlanSettler"/>): full when the confirmed people plus the people hired
/// outside reach the number needed. A plan short of people can still run: the screens warn, nothing is blocked. The person in charge locks the team (<see cref="LockAsync"/>, "Đã chốt"; short is allowed after a confirmation);
/// a locked plan takes no more invitations until it is opened again (<see cref="UnlockAsync"/>). An invited employee answers in the Mini App (<see cref="AnswerAsync"/>).
/// </summary>
public sealed class WorkDayPlanStaffingService(
    IWorkDayPlanRepository plans,
    IWorkAssignmentRepository assignments,
    IAttendanceRepository attendances,
    IEmployeeRepository employees,
    IEmployeeRequestRepository leaves,
    IJobTypeRepository jobTypes,
    EmployeeCallerAccess callers,
    WorkAssignmentService work,
    WorkDayPlanAccess access,
    WorkDayPlanViews views,
    WorkDayPlanSettler settler,
    WorkDayPlanNotifier notifier,
    WorkInvitationZns zns,
    PayPeriodLock payPeriods,
    RecordCrewAttendance crewAttendance,
    RowVersionGuard rowVersions,
    ICurrentUser user,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private const string RecordType = nameof(WorkDayPlan);

    // ---- Choosing the people ----

    /// <summary>
    /// Invites employees: each is put on the plan as Invited with the deadline (15, 30 or 60 minutes from now) and told. A person invited and not answered, or who answered Yes or No, is skipped; a person whose earlier invitation ended
    /// (declined, expired, unsuccessful) is invited again. The deadline never passes the start of the plan (when it has not started yet): it is cut to it. A ZNS message rings the phone of each invited employee who has an
    /// account and a phone number (<see cref="WorkInvitationZns"/>). 409 when the plan is full (nobody more is needed), locked, over, or its day has passed; 400 MSG-GEN-01 <c>Employees</c> for an employee who is not
    /// working or not one the caller sees.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> InviteAsync(Guid planId, InviteWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var ids = request.EmployeeIds?.Distinct().ToList();
        var minutes = request.DeadlineMinutes ?? WorkDayPlanRules.DefaultDeadlineMinutes;
        var invalid = new List<string>();
        if (ids is null || ids.Count is 0 or > WorkDayPlanRules.MaxPeoplePerRequest || ids.Any(i => i == Guid.Empty))
        {
            invalid.Add("Employees");
        }

        if (!WorkDayPlanRules.DeadlineChoices.Contains(minutes))
        {
            invalid.Add("Deadline minutes");
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        var loaded = await LoadForStaffAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        if (plan.WorkDate < timeProvider.Today())
        {
            return PastDay(plan);
        }

        if (LockedRefusal(plan) is { } locked)
        {
            return locked;
        }

        if (WorkDayPlanRules.IsFull(plan))
        {
            return Refused($"Kế hoạch {plan.Code} đã đủ người nên không cần mời thêm.", "PLAN_FULL");
        }

        var caller = await callers.GetAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        // The answer is wanted before the work starts: a plan that has not started cuts the deadline to its start (one already started keeps the time chosen).
        var deadline = plan.StartsAt is { } startsAt && startsAt > now ? WorkDayPlanRules.EffectiveDeadline(plan, now.AddMinutes(minutes)) : now.AddMinutes(minutes);
        var invited = new List<WorkDayPlanMember>();
        foreach (var employeeId in ids!)
        {
            var member = plan.Members.FirstOrDefault(m => m.EmployeeId == employeeId);
            if (member is not null)
            {
                if (!WorkDayPlanRules.CanInviteAgain(member.State))
                {
                    continue;
                }

                (member.State, member.InvitedAt, member.Deadline, member.RespondedAt, member.Reason, member.AddedByAccountId) =
                    (WorkDayMemberState.Invited, now, deadline, null, null, user.AccountId);
                unitOfWork.MarkChanged(member);
            }
            else
            {
                var employee = await employees.GetForEditAsync(employeeId, cancellationToken);
                if (employee is null || employee.StatusId != StatusIds.Employee.Working || !caller.Sees(employee))
                {
                    return AppError.InvalidFields(["Employees"]);
                }

                member = new WorkDayPlanMember
                {
                    Plan = plan, PlanId = plan.Id, Employee = employee, EmployeeId = employee.Id, State = WorkDayMemberState.Invited, InvitedAt = now, Deadline = deadline, AddedByAccountId = user.AccountId,
                };
                plans.AddMember(member);
                if (!plan.Members.Contains(member))
                {
                    plan.Members.Add(member);
                }
            }

            invited.Add(member);
            audit.Record(new AuditEntry("WorkDayPlan.MemberInvited", RecordType)
            {
                RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, After = new { Employee = member.Employee.FullName, member.Employee.Code, Deadline = deadline },
            });
        }

        await notifier.InvitedAsync(plan, invited.Select(m => m.Employee.AccountId).OfType<Guid>().ToList(), deadline, cancellationToken);
        await settler.SettleAsync(plan, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        // After the save, so a message is never queued for an invitation that was not kept; the background sender delivers it and a failure never undoes the invitation.
        zns.Queue(plan, invited, deadline);
        return await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>
    /// Confirms for a person who has not answered, declined or whose invitation ended: they get the assignment of the day at once. The reason is required (at most 500 characters). 404 for a member not on the plan; 409
    /// MSG-LABOR-06 (the person is on another raft outside the plans that day: send <c>moveExisting</c> to move them) or MSG-LABOR-07 (checked in) or the pay period lock; 409 BUSY_ELSEWHERE when the person is on
    /// another plan of the day whose times overlap (nobody is taken off the other plan); 409 PLAN_LOCKED on a locked plan; a person already confirmed stays as is.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> ConfirmAsync(Guid planId, Guid memberId, ConfirmWorkDayMemberRequest request, CancellationToken cancellationToken)
    {
        var reason = request.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > WorkDayPlanRules.MaxReasonLength)
        {
            return AppError.InvalidFields(["Reason"]);
        }

        var loaded = await LoadForStaffAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        var member = plan.Members.FirstOrDefault(m => m.Id == memberId);
        if (member is null)
        {
            return AppError.NotFound;
        }

        return await ConfirmMemberAsync(plan, member, reason, request.MoveExisting, isNew: false, cancellationToken);
    }

    /// <summary>
    /// Confirms for an employee, put on the plan at once as ConfirmedOnBehalf when not on it (no invitation and no invitation notice: the person in charge already has their word, by phone). An employee already on the plan is
    /// confirmed as <see cref="ConfirmAsync"/> does. 400 MSG-GEN-01 <c>Employee</c> or <c>Reason</c>; the rest as <see cref="ConfirmAsync"/>.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> ConfirmEmployeeAsync(Guid planId, ConfirmWorkDayEmployeeRequest request, CancellationToken cancellationToken)
    {
        var reason = request.Reason?.Trim();
        var invalid = new List<string>();
        if (request.EmployeeId is not { } employeeId || employeeId == Guid.Empty)
        {
            invalid.Add("Employee");
        }

        if (string.IsNullOrEmpty(reason) || reason.Length > WorkDayPlanRules.MaxReasonLength)
        {
            invalid.Add("Reason");
        }

        if (invalid.Count > 0)
        {
            return AppError.InvalidFields(invalid);
        }

        var loaded = await LoadForStaffAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        var member = plan.Members.FirstOrDefault(m => m.EmployeeId == request.EmployeeId);
        var isNew = false;
        if (member is null)
        {
            var employee = await employees.GetForEditAsync(request.EmployeeId!.Value, cancellationToken);
            var caller = await callers.GetAsync(cancellationToken);
            if (employee is null || employee.StatusId != StatusIds.Employee.Working || !caller.Sees(employee))
            {
                return AppError.InvalidFields(["Employee"]);
            }

            // Not added to the plan yet: it joins only once the assignment is placed, so no save in between can keep a member with no assignment.
            member = new WorkDayPlanMember
            {
                Plan = plan, PlanId = plan.Id, Employee = employee, EmployeeId = employee.Id, State = WorkDayMemberState.Invited, InvitedAt = timeProvider.GetUtcNow(), AddedByAccountId = user.AccountId,
            };
            isNew = true;
        }

        return await ConfirmMemberAsync(plan, member, reason!, request.MoveExisting, isNew, cancellationToken);
    }

    private Task<Result<WorkDayPlanItem>> ConfirmMemberAsync(
        WorkDayPlan plan, WorkDayPlanMember member, string reason, bool moveExisting, bool isNew, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => ConfirmMemberCoreAsync(plan, member, reason, moveExisting, isNew, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<WorkDayPlanItem>> ConfirmMemberCoreAsync(
        WorkDayPlan plan, WorkDayPlanMember member, string reason, bool moveExisting, bool isNew, CancellationToken cancellationToken)
    {
        if (!WorkDayPlanRules.CanConfirmOnBehalf(member.State))
        {
            return await views.DetailAsync(plan, cancellationToken);
        }

        if (LockedRefusal(plan) is { } locked)
        {
            return locked;
        }

        if (plan.WorkDate < timeProvider.Today())
        {
            return PastDay(plan);
        }

        var job = await JobOfAsync(plan, cancellationToken);
        if (!job.IsSuccess)
        {
            return job.Error!;
        }

        var staged = await work.StagePlanCrewAsync(plan, job.Value, [member.EmployeeId], moveExisting, cancellationToken);
        if (!staged.IsSuccess)
        {
            return staged.Error!;
        }

        if (isNew)
        {
            plans.AddMember(member);
            if (!plan.Members.Contains(member))
            {
                plan.Members.Add(member);
            }
        }

        var before = member.State;
        member.State = WorkDayMemberState.ConfirmedOnBehalf;
        member.Reason = reason;
        member.RespondedAt = timeProvider.GetUtcNow();
        member.ConfirmedByAccountId = user.AccountId;
        member.WorkAssignmentId = staged.Value![member.EmployeeId].Id;
        unitOfWork.MarkChanged(member);
        audit.Record(new AuditEntry("WorkDayPlan.MemberConfirmedOnBehalf", RecordType)
        {
            RecordId = plan.Id,
            RecordCode = plan.Code,
            ZoneId = plan.ZoneId,
            Before = new { Employee = member.Employee.FullName, State = before.ToString() },
            After = new { Employee = member.Employee.FullName, State = member.State.ToString() },
            Reason = reason,
        });
        await settler.SettleAsync(plan, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>
    /// Takes a person off the plan, in any state; a confirmed person loses the assignment of the day, unless they checked in (409 MSG-LABOR-07). A plan that is no longer full goes back to Staffing, unless the work started.
    /// </summary>
    public Task<Result<WorkDayPlanItem>> RemoveMemberAsync(Guid planId, Guid memberId, RemoveWorkDayMemberRequest? request, CancellationToken cancellationToken) =>
        unitOfWork.ExecuteInTransactionAsync(() => RemoveMemberCoreAsync(planId, memberId, request, cancellationToken), result => result.IsSuccess, cancellationToken);

    private async Task<Result<WorkDayPlanItem>> RemoveMemberCoreAsync(Guid planId, Guid memberId, RemoveWorkDayMemberRequest? request, CancellationToken cancellationToken)
    {
        var reason = request?.Reason?.Trim();
        if (reason is { Length: > WorkDayPlanRules.MaxReasonLength })
        {
            return AppError.InvalidFields(["Reason"]);
        }

        var loaded = await LoadForStaffAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        var member = plan.Members.FirstOrDefault(m => m.Id == memberId);
        if (member is null)
        {
            return AppError.NotFound;
        }

        (Guid EmployeeId, DateOnly Date)? promote = null;
        if (member.WorkAssignmentId is { } assignmentId && await assignments.GetAsync(assignmentId, cancellationToken) is { } assignment && assignment.WorkDayPlanId == plan.Id)
        {
            if (await work.StageRemovePlanAssignmentAsync(assignment, cancellationToken) is { } refused)
            {
                return refused;
            }

            // The person's day had this as its first assignment: the next one of the day takes its place.
            promote = (assignment.EmployeeId, assignment.Date);
        }

        plan.Members.Remove(member);
        plans.RemoveMember(member);
        audit.Record(new AuditEntry("WorkDayPlan.MemberRemoved", RecordType)
        {
            RecordId = plan.Id,
            RecordCode = plan.Code,
            ZoneId = plan.ZoneId,
            Before = new { Employee = member.Employee.FullName, member.Employee.Code, State = member.State.ToString() },
            Reason = string.IsNullOrEmpty(reason) ? null : reason,
        });
        if (member.State is WorkDayMemberState.Invited or WorkDayMemberState.Accepted or WorkDayMemberState.ConfirmedOnBehalf)
        {
            await notifier.RemovedAsync(plan, member.Employee.AccountId, cancellationToken);
        }

        await settler.SettleAsync(plan, cancellationToken);
        // A locked or running plan stays as it is when a person goes: the person in charge is told it is short now, and nothing is blocked.
        if (plan.Status is WorkDayPlanStatus.Locked or WorkDayPlanStatus.InProgress)
        {
            await notifier.WorkingShortAsync(plan, WorkDayPlanRules.StatusName(plan.Status).ToLowerInvariant(), user.AccountId, cancellationToken);
        }

        if (promote is { } day)
        {
            await work.NormalizeFirstAsync([day], cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>
    /// Sets the number of people needed (1 to 500). Raising it can make a Ready plan short again (before the work starts); lowering it can make a Staffing plan Ready, which ends the invitations still waiting.
    /// 400 MSG-GEN-01 <c>Required people</c>; 409 MSG06 for a stale <c>rowVersion</c>; 403 for a Zone Manager on a harvest plan (the Owner sets it).
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> SetRequiredPeopleAsync(Guid planId, SetWorkDayRequiredPeopleRequest request, CancellationToken cancellationToken)
    {
        if (!WorkDayPlanRules.ValidRequiredPeople(request.RequiredPeople))
        {
            return AppError.InvalidFields(["Required people"]);
        }

        var loaded = await LoadForStaffAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        if (!WorkDayPlanAccess.MayEdit((await access.CurrentAsync(cancellationToken))!, plan))
        {
            return AppError.Forbidden;
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (plan.RequiredPeople != request.RequiredPeople)
        {
            audit.Record(new AuditEntry("WorkDayPlan.RequiredPeopleChanged", RecordType)
            {
                RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { plan.RequiredPeople }, After = new { RequiredPeople = request.RequiredPeople },
            });
            plan.RequiredPeople = request.RequiredPeople!.Value;
        }

        await settler.SettleAsync(plan, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await views.DetailAsync(plan, cancellationToken);
    }

    // ---- The invited employee answers ----

    /// <summary>
    /// The places of the employee profile linked to the caller's account on the plans of today or later, in any state: the invitations to answer in the Mini App (owner decision of 30/11/2026). 403 for an
    /// account with no employee profile.
    /// </summary>
    public async Task<Result<IReadOnlyList<MyWorkDayInvitation>>> MyInvitationsAsync(CancellationToken cancellationToken)
    {
        var employee = await CallerEmployeeAsync(cancellationToken);
        if (employee is null || employee.StatusId != StatusIds.Employee.Working)
        {
            return AppError.Forbidden;
        }

        var now = timeProvider.GetUtcNow();
        var today = timeProvider.Today();
        var mine = await plans.ListPlansOfEmployeeAsync(employee.Id, today, cancellationToken);
        return Result<IReadOnlyList<MyWorkDayInvitation>>.Success(
            mine.SelectMany(p => p.Members.Where(m => m.EmployeeId == employee.Id).Select(m => InvitationOf(p, m, now, today))).ToList());
    }

    private const int MaxAnswerAttempts = 3;

    /// <summary>
    /// The invited employee accepts or declines in the Mini App. Only the caller's own place on the plan is answered. Accepting gives an assignment of the day as confirming does and may fill the plan; declining keeps the
    /// optional reason. A person who declined may accept until the deadline while the plan is not full or locked. The person in charge is told. Whoever cannot take the place any more (the plan full, locked or over, the
    /// deadline passed, an invitation that expired) gets 200 with the state Unsuccessful, the loser of two answers to the last place included: a save that meets another answer is read again, up to three times. The same answer
    /// sent again, or any answer to an invitation that ended for good, returns the stored state; declining a place already accepted, and a day that has passed, are 409 NOT_PENDING. 400 MSG-GEN-01 <c>Accept</c> or <c>Reason</c>;
    /// 403 for an account with no employee profile or one whose employee left; 404 when the employee is not on the plan; 409 BUSY_ELSEWHERE for an employee who is on another plan of the day whose times overlap or
    /// on other work (the person in charge moves them by confirming on their behalf); 409 CANNOT_ACCEPT with a sentence for the employee when the assignment is refused (checked in, pay period closed, raft or job not
    /// in use): "Hãy báo người phụ trách kế hoạch {code}".
    /// </summary>
    public async Task<Result<MyWorkDayInvitation>> AnswerAsync(Guid planId, AnswerWorkDayInvitationRequest request, CancellationToken cancellationToken)
    {
        var reason = request.Reason?.Trim();
        if (request.Accept is not { } accept)
        {
            return AppError.InvalidFields(["Accept"]);
        }

        if (reason is { Length: > WorkDayPlanRules.MaxReasonLength })
        {
            return AppError.InvalidFields(["Reason"]);
        }

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await unitOfWork.ExecuteInTransactionAsync(
                    () => AnswerOnceAsync(planId, accept, string.IsNullOrEmpty(reason) ? null : reason, cancellationToken), result => result.IsSuccess, cancellationToken);
            }
            catch (Exception exception) when (exception is ConcurrencyConflictException or DuplicateRecordException && attempt < MaxAnswerAttempts)
            {
                // Another answer or an assignment of the same person got in first: forget this attempt and read the plan again; the rules then give the answer the plan has now.
                unitOfWork.DiscardChanges();
            }
            catch (DuplicateRecordException)
            {
                unitOfWork.DiscardChanges();
                return Refused("Bạn vừa được xếp vào việc khác trong ngày nên chưa thể nhận kế hoạch này. Hãy báo người phụ trách.", "BUSY_ELSEWHERE");
            }
        }
    }

    private async Task<Result<MyWorkDayInvitation>> AnswerOnceAsync(Guid planId, bool accept, string? reason, CancellationToken cancellationToken)
    {
        var employee = await CallerEmployeeAsync(cancellationToken);
        if (employee is null || employee.StatusId != StatusIds.Employee.Working)
        {
            return AppError.Forbidden;
        }

        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        var member = plan?.Members.FirstOrDefault(m => m.EmployeeId == employee.Id);
        if (plan is null || member is null)
        {
            return AppError.NotFound;
        }

        var now = timeProvider.GetUtcNow();
        var today = timeProvider.Today();
        // The same answer again, and any answer to an invitation that ended for good, show what is stored; so does a "no" to one that ended without the person.
        var settled = member.State is WorkDayMemberState.Accepted or WorkDayMemberState.ConfirmedOnBehalf;
        if (member.State == (accept ? WorkDayMemberState.Accepted : WorkDayMemberState.Declined)
            || member.State == WorkDayMemberState.Unsuccessful
            || (!accept && member.State is WorkDayMemberState.Expired))
        {
            return InvitationOf(plan, member, now, today);
        }

        if (settled && accept)
        {
            return InvitationOf(plan, member, now, today);
        }

        if (settled)
        {
            return Refused($"Bạn đã nhận kế hoạch {plan.Code}. Hãy báo người phụ trách nếu bạn không đi được.", "NOT_PENDING");
        }

        if (plan.WorkDate < today)
        {
            return Refused($"Ngày {plan.WorkDate:dd/MM/yyyy} của kế hoạch {plan.Code} đã qua nên không thể trả lời lời mời.", "NOT_PENDING");
        }

        if (accept && WorkDayPlanRules.CanAnswer(plan, member, now))
        {
            var job = await JobOfAsync(plan, cancellationToken);
            if (!job.IsSuccess)
            {
                return ForEmployee(job.Error!, plan);
            }

            var staged = await work.StageAcceptedInvitationAsync(plan, job.Value, member.EmployeeId, cancellationToken);
            if (!staged.IsSuccess)
            {
                return ForEmployee(staged.Error!, plan);
            }

            member.WorkAssignmentId = staged.Value!.Id;
        }

        var before = member.State;
        var answer = WorkDayPlanRules.Answer(plan, member, accept, reason, now);
        unitOfWork.MarkChanged(member);
        var action = answer != WorkDayAnswer.Taken ? "WorkDayPlan.MemberUnsuccessful" : accept ? "WorkDayPlan.MemberAccepted" : "WorkDayPlan.MemberDeclined";
        audit.Record(new AuditEntry(action, RecordType)
        {
            RecordId = plan.Id,
            RecordCode = plan.Code,
            ZoneId = plan.ZoneId,
            Before = new { Employee = member.Employee.FullName, State = before.ToString() },
            After = new { Employee = member.Employee.FullName, State = member.State.ToString() },
            Reason = member.Reason,
        });
        var settlement = await settler.SettleAsync(plan, cancellationToken);
        if (answer == WorkDayAnswer.Taken && !settlement.BecameReady)
        {
            await notifier.AnsweredAsync(plan, member, user.AccountId, cancellationToken);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        return InvitationOf(plan, member, now, today);
    }

    /// <summary>
    /// A refusal to put the employee on the plan, as the employee reads it: MSG-LABOR-06 (work elsewhere) is BUSY_ELSEWHERE, a BUSY_ELSEWHERE of two plans with overlapping times stays, and every other refusal made for
    /// the person in charge (MSG-LABOR-07 checked in, MSG-LABOR-04 closed pay period, raft, zone or job type not in use) becomes a Vietnamese sentence with <c>reasonCode</c> CANNOT_ACCEPT that names the person to ask.
    /// </summary>
    private static AppError ForEmployee(AppError error, WorkDayPlan plan)
    {
        if (error.Details?.GetValueOrDefault("reasonCode") is "BUSY_ELSEWHERE" or "JOB_TYPE_MISSING")
        {
            return error;
        }

        if (error.Message.Code == MessageCodes.Labor06)
        {
            return Refused($"Ngày {plan.WorkDate:dd/MM/yyyy} bạn đã có việc ở nơi khác. Hãy báo người phụ trách kế hoạch {plan.Code} nếu muốn chuyển sang kế hoạch này.", "BUSY_ELSEWHERE");
        }

        var ask = $"Hãy báo người phụ trách kế hoạch {plan.Code}.";
        var text = error.Message.Code switch
        {
            MessageCodes.Labor07 => $"Hôm nay bạn đã chấm công ở việc khác nên chưa thể nhận kế hoạch {plan.Code}. {ask}",
            MessageCodes.Labor04 => $"Kỳ lương của ngày {plan.WorkDate:dd/MM/yyyy} đã chốt nên chưa thể nhận kế hoạch {plan.Code}. {ask}",
            _ when error.Kind == ErrorKind.Forbidden => $"Bạn chưa thể nhận kế hoạch {plan.Code} lúc này. {ask}",
            _ => $"Bè, khu vực hoặc loại công việc của kế hoạch {plan.Code} đang không dùng được nên bạn chưa thể nhận. {ask}",
        };
        return Refused(text, "CANNOT_ACCEPT");
    }

    // ---- Locking the team ----

    /// <summary>
    /// "Chốt lịch": the person in charge (or the Owner) fixes the team of a plan that has not started, on or before its day. The invitations still waiting end as Unsuccessful and their people are told, nobody new can be
    /// invited or confirmed (409 PLAN_LOCKED; open the plan again to add people), and everyone who accepted is told "Lịch đã chốt". A plan short of people is locked only with <c>confirmShort</c> true: without it
    /// 409 CONFIRM_SHORT (<c>missing</c>, <c>required</c>, <c>present</c>) is the question to ask; the person in charge is told when someone else locks a short plan. The attendance code and the hand-over of a harvest plan
    /// open once the plan is locked. Locking a locked plan changes nothing. 403 for anyone but the person in charge or the Owner; 409 PLAN_STARTED once the work started, PAST_DAY, PLAN_CLOSED; 409 MSG06 for a stale <c>rowVersion</c>.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> LockAsync(Guid planId, LockWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var loaded = await LoadForPersonInChargeAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        if (plan.Status == WorkDayPlanStatus.Locked)
        {
            return await views.DetailAsync(plan, cancellationToken);
        }

        if (!WorkDayPlanRules.CanLock(plan.Status))
        {
            return Refused($"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể chốt lịch.", plan.Status == WorkDayPlanStatus.InProgress ? "PLAN_STARTED" : "PLAN_CLOSED");
        }

        if (plan.WorkDate < timeProvider.Today())
        {
            return PastDay(plan);
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var missing = WorkDayPlanRules.Missing(plan);
        if (missing > 0 && !request.ConfirmShort)
        {
            return AppError.Conflict(
                UserMessages.WorkPlanRefused($"Kế hoạch {plan.Code} còn thiếu {missing} người ({WorkDayPlanRules.Present(plan)}/{plan.RequiredPeople}). Bạn vẫn muốn chốt lịch?"),
                new Dictionary<string, object?>
                {
                    ["reasonCode"] = "CONFIRM_SHORT", ["missing"] = missing, ["required"] = plan.RequiredPeople, ["present"] = WorkDayPlanRules.Present(plan), ["workDayPlanId"] = plan.Id,
                });
        }

        await StageLockAsync(plan, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        zns.QueueWorkOrder(plan, user.AccountId);
        return await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>The refusal of locking a plan that is not Staffing or Ready, or whose day has passed (never the short-of-people question); null when it can be locked now.</summary>
    public AppError? LockRefusal(WorkDayPlan plan)
    {
        if (!WorkDayPlanRules.CanLock(plan.Status))
        {
            return Refused($"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể chốt lịch.", plan.Status == WorkDayPlanStatus.InProgress ? "PLAN_STARTED" : "PLAN_CLOSED");
        }

        return plan.WorkDate < timeProvider.Today() ? PastDay(plan) : null;
    }

    /// <summary>
    /// Locks the plan (already checked with <see cref="LockRefusal"/> and, when short, confirmed): the waiting invitations end, the team is told, the person in charge gets the work order and the Owner or manager who
    /// locked is not told of their own act. Nothing is saved; the caller saves and then queues the work-order message (<see cref="QueueWorkOrder"/>).
    /// </summary>
    public async Task StageLockAsync(WorkDayPlan plan, CancellationToken cancellationToken)
    {
        var missing = WorkDayPlanRules.Missing(plan);
        var from = plan.Status;
        var ended = WorkDayPlanRules.Lock(plan, timeProvider.GetUtcNow());
        unitOfWork.MarkChanged(plan);
        audit.Record(new AuditEntry("WorkDayPlan.StatusChanged", RecordType)
        {
            RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { Status = from.ToString() },
            After = new { Status = plan.Status.ToString(), Present = WorkDayPlanRules.Present(plan), plan.RequiredPeople }, Reason = missing > 0 ? $"Locked while short of {missing}." : null,
        });
        foreach (var member in ended)
        {
            audit.Record(new AuditEntry("WorkDayPlan.MemberUnsuccessful", RecordType)
            {
                RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, After = new { Employee = member.Employee.FullName, State = member.State.ToString() }, Reason = "The plan was locked.",
            });
        }

        await notifier.UnsuccessfulAsync(plan, ended.Select(m => m.Employee.AccountId).OfType<Guid>().ToList(), cancellationToken);
        await notifier.LockedAsync(plan, AccountsOfTeam(plan), cancellationToken);
        // Locking hands the work order to the person in charge when someone else locked it: a notice and, with a template, a message to their phone.
        await notifier.WorkOrderAsync(plan, user.AccountId, cancellationToken);
        await notifier.WorkingShortAsync(plan, "đã chốt lịch", user.AccountId, cancellationToken);
    }

    /// <summary>Queues the ZNS work order of a plan that was just locked and saved (when a template is set and someone else locked it).</summary>
    public void QueueWorkOrder(WorkDayPlan plan) => zns.QueueWorkOrder(plan, user.AccountId);

    /// <summary>
    /// "Mở lại lịch": a locked plan that has not started goes back to Ready (full) or Staffing, so people can be invited, confirmed and taken off again; the people on it are told. 409 PLAN_NOT_LOCKED for a plan that
    /// is not locked, PLAN_STARTED once the work started. Same callers as <see cref="LockAsync"/>.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> UnlockAsync(Guid planId, UnlockWorkDayPlanRequest request, CancellationToken cancellationToken)
    {
        var loaded = await LoadForPersonInChargeAsync(planId, cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded.Error!;
        }

        var plan = loaded.Value!;
        if (plan.Status != WorkDayPlanStatus.Locked)
        {
            return Refused(
                $"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)}, không phải đã chốt nên không thể mở lại.",
                plan.Status == WorkDayPlanStatus.InProgress ? "PLAN_STARTED" : WorkDayPlanGateRules.PlanNotLocked);
        }

        if (plan.WorkDate < timeProvider.Today())
        {
            return PastDay(plan);
        }

        if (request.RowVersion is not null && await rowVersions.CheckAsync(plan, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        WorkDayPlanRules.Unlock(plan);
        unitOfWork.MarkChanged(plan);
        audit.Record(new AuditEntry("WorkDayPlan.StatusChanged", RecordType)
        {
            RecordId = plan.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId, Before = new { Status = nameof(WorkDayPlanStatus.Locked) }, After = new { Status = plan.Status.ToString() },
        });
        await notifier.UnlockedAsync(plan, AccountsOfTeam(plan), cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await views.DetailAsync(plan, cancellationToken);
    }

    /// <summary>The accounts of the people who accepted, or were confirmed for, the plan.</summary>
    private static IReadOnlyCollection<Guid> AccountsOfTeam(WorkDayPlan plan) =>
        plan.Members.Where(m => m.IsConfirmed).Select(m => m.Employee.AccountId).OfType<Guid>().Distinct().ToList();

    /// <summary>The plan for its person in charge or the Owner: another caller who sees it gets 403, one who does not 404; 409 for a plan that is over.</summary>
    private async Task<Result<WorkDayPlan>> LoadForPersonInChargeAsync(Guid planId, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null)
        {
            return AppError.Forbidden;
        }

        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null || !WorkDayPlanAccess.MaySee(who, plan))
        {
            return AppError.NotFound;
        }

        if (!WorkDayPlanAccess.MayLock(who, plan))
        {
            return AppError.Forbidden;
        }

        return WorkDayPlanRules.Open(plan.Status)
            ? plan
            : Refused($"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể chốt hay mở lại lịch.", "PLAN_CLOSED");
    }

    // ---- Warnings for the picker ----

    /// <summary>
    /// What the day looks like for these employees, for the picker to warn (never to block): approved leave, an assignment on a raft or on a plan that is not over, or checked in and still at work. The caller needs WORK_ASSIGNMENTS Create in some zone (the API checks).
    /// </summary>
    public async Task<Result<IReadOnlyList<WorkDayAvailabilityRow>>> AvailabilityAsync(DateOnly date, IReadOnlyCollection<Guid>? employeeIds, CancellationToken cancellationToken)
    {
        var ids = employeeIds?.Distinct().ToList();
        if (date == default || ids is null || ids.Count is 0 or > WorkDayPlanRules.MaxPeoplePerRequest)
        {
            return AppError.InvalidFields([date == default ? "Date" : "Employees"]);
        }

        var onLeave = (await leaves.ListApprovedLeaveAsync(ids, date, cancellationToken)).Select(l => l.EmployeeId).ToHashSet();
        var periods = (await assignments.ListOfEmployeesAsync(ids, date, cancellationToken))
            .Where(a => a.WorkDayPlan is not { } p || !WorkDayPlanRules.IsOver(p)).GroupBy(a => a.EmployeeId).ToDictionary(g => g.Key, g => WorkPeriods.Ordered(g)[0]);
        var attended = (await attendances.ListOfEmployeesAsync(ids, date, cancellationToken)).Where(a => a.CheckInAt is not null && a.CheckOutAt is null).Select(a => a.EmployeeId).ToHashSet();
        return Result<IReadOnlyList<WorkDayAvailabilityRow>>.Success(ids.Select(id =>
        {
            periods.TryGetValue(id, out var first);
            return new WorkDayAvailabilityRow(id, onLeave.Contains(id), attended.Contains(id), first?.WorkDayPlanId, first is null ? null : first.Raft?.Code ?? $"{first.Zone.Code} (zone)");
        }).ToList());
    }

    // ---- Following the plan ----

    /// <summary>
    /// The assignments of the plan follow its new day, time and place: they move to <paramref name="newDate"/>, <paramref name="newZoneId"/> and <paramref name="newRaftId"/>, and the assignment a person has for a
    /// second plan of the day starts at the new start. Everything is checked before anything changes: nobody on the plan has checked in, the new day is today or later, the pay periods of both days are open, nobody has
    /// other work outside the plans or a check-in on the new day, and nobody who is on the plan has another plan of the day whose times overlap the new ones (409 BUSY_ELSEWHERE naming them). A refusal is the answer
    /// and leaves the assignments as they are. The earliest assignment of each person's days (the old day and the new) becomes the first, which saves what is pending, so it belongs in a transaction. A plan that is
    /// running keeps its times and assignments: its people are at work. The plan gets the new day and times here; the caller saves the rest.
    /// </summary>
    public async Task<AppError?> FollowPlaceAsync(
        WorkDayPlan plan, DateOnly newDate, DateTimeOffset? newStartsAt, DateTimeOffset? newEndsAt, Guid newZoneId, Guid? newRaftId, CancellationToken cancellationToken)
    {
        var linked = (await assignments.ListOfPlansAsync([plan.Id], cancellationToken)).Where(a => a.WorkDayPlanId == plan.Id).ToList();
        var moving = linked.Where(a => a.Date != newDate || a.ZoneId != newZoneId || a.RaftId != newRaftId).ToList();
        var timeChanged = plan.StartsAt != newStartsAt || plan.ExpectedEndAt != newEndsAt;
        var running = plan.Status == WorkDayPlanStatus.InProgress;
        if (linked.Count == 0 || moving.Count == 0 && (!timeChanged || running))
        {
            return null;
        }

        foreach (var day in moving.Select(a => a.Date).Distinct())
        {
            var ids = moving.Where(a => a.Date == day).Select(a => a.EmployeeId).ToList();
            if ((await attendances.ListOfEmployeesAsync(ids, day, cancellationToken)).FirstOrDefault(a => a.CheckInAt is not null) is { } attended)
            {
                return AppError.Conflict(
                    WorkMessages.AlreadyCheckedIn(moving.First(a => a.EmployeeId == attended.EmployeeId).Employee.FullName),
                    new Dictionary<string, object?> { ["employeeId"] = attended.EmployeeId });
            }

            if (await payPeriods.CheckAsync(day, cancellationToken) is { } lockedOld)
            {
                return lockedOld;
            }
        }

        if (moving.Any(a => a.Date != newDate))
        {
            if (newDate < timeProvider.Today())
            {
                return Refused($"Không thể chuyển kế hoạch {plan.Code} sang ngày {newDate:dd/MM/yyyy} đã qua.", "PAST_DAY");
            }

            if (await payPeriods.CheckAsync(newDate, cancellationToken) is { } lockedNew)
            {
                return lockedNew;
            }

            var ids = moving.Select(a => a.EmployeeId).ToList();
            var taken = (await assignments.ListOfEmployeesAsync(ids, newDate, cancellationToken)).FirstOrDefault(a => a.StartsAt is null && a.WorkDayPlanId is null);
            var attendedNew = (await attendances.ListOfEmployeesAsync(ids, newDate, cancellationToken)).FirstOrDefault(a => a.CheckInAt is not null);
            if (taken is not null || attendedNew is not null)
            {
                var name = moving.First(a => a.EmployeeId == (taken?.EmployeeId ?? attendedNew!.EmployeeId)).Employee.FullName;
                return AppError.Conflict(UserMessages.PlanStaffingDateTaken(plan.Code, name, newDate));
            }
        }

        // The people of the plan must not meet another plan of theirs at the new time (a running plan keeps its times, so it is not asked).
        var attendedThatDay = new Dictionary<Guid, Attendance>();
        if (!running)
        {
            var asked = new WorkDayPlan { Code = plan.Code, WorkDate = newDate, StartsAt = newStartsAt, ExpectedEndAt = newEndsAt };
            var everyone = linked.Select(a => a.EmployeeId).Distinct().ToList();
            attendedThatDay = (await attendances.ListOfEmployeesAsync(everyone, newDate, cancellationToken)).ToDictionary(a => a.EmployeeId);
            var meeting = (await assignments.ListOfEmployeesAsync(everyone, newDate, cancellationToken))
                .Where(a => a.WorkDayPlanId is { } other && other != plan.Id && (a.WorkDayPlan is null || WorkDayPlanRules.Overlaps(asked, a.WorkDayPlan))).ToList();
            if (meeting.Count > 0)
            {
                var names = string.Join(", ", meeting.Select(a => a.Employee.FullName).Distinct());
                var others = string.Join(", ", meeting.Select(a => a.WorkDayPlan?.Code).OfType<string>().Distinct());
                return AppError.Conflict(
                    UserMessages.WorkPlanRefused($"Không thể đổi ngày hoặc giờ của kế hoạch {plan.Code}: {names} đã có kế hoạch {(others.Length > 0 ? others + " " : string.Empty)}trùng giờ. Hãy bỏ người này khỏi một trong hai kế hoạch hoặc chọn giờ khác."),
                    new Dictionary<string, object?>
                    {
                        ["reasonCode"] = "BUSY_ELSEWHERE", ["employeeIds"] = meeting.Select(a => a.EmployeeId).Distinct().ToList(), ["otherPlanCodes"] = meeting.Select(a => a.WorkDayPlan?.Code).OfType<string>().Distinct().ToList(),
                    });
            }
        }

        var oldDay = plan.WorkDate;
        var affected = new List<(Guid EmployeeId, DateOnly Date)>();
        foreach (var assignment in linked)
        {
            var from = Snapshot(assignment, plan);
            var wasFirst = assignment.StartsAt is null;
            var moved = assignment.Date != newDate || assignment.ZoneId != newZoneId || assignment.RaftId != newRaftId;
            if (moved)
            {
                affected.Add((assignment.EmployeeId, assignment.Date));
                (assignment.Date, assignment.ZoneId, assignment.RaftId) = (newDate, newZoneId, newRaftId);
            }

            if (!running && newStartsAt is { } start)
            {
                // A second plan's assignment starts at the plan's start, after any completed work of the day; the first of a day has none and is picked again below.
                if (assignment.StartsAt is not null || moved && wasFirst)
                {
                    assignment.StartsAt = WorkPeriods.PlannedStart(start, attendedThatDay.GetValueOrDefault(assignment.EmployeeId), WorkRules.Now(timeProvider));
                }
            }
            else if (moved && wasFirst)
            {
                assignment.StartsAt = plan.StartsAt ?? new DateTimeOffset(newDate.ToDateTime(TimeOnly.MinValue), BusinessClock.UtcOffset);
            }

            affected.Add((assignment.EmployeeId, newDate));
            if (moved)
            {
                audit.Record(new AuditEntry("WorkAssignment.Updated", nameof(WorkAssignment))
                {
                    RecordId = assignment.Id, RecordCode = assignment.Employee.Code, ZoneId = newZoneId, Before = from, After = Snapshot(assignment, plan),
                    Reason = $"Kế hoạch ngày làm {plan.Code} đổi ngày hoặc nơi làm.",
                });
            }
        }

        if (!running)
        {
            (plan.WorkDate, plan.StartsAt, plan.ExpectedEndAt) = (newDate, newStartsAt, newEndsAt);
        }
        else
        {
            plan.WorkDate = newDate;
        }

        await work.NormalizeFirstAsync(affected.Select(a => a).Concat(linked.Select(a => (a.EmployeeId, oldDay))), cancellationToken);
        return null;
    }

    /// <summary>
    /// The day, the time or the place of the plan changed: the people on it (invited or confirmed) are told. Nothing is saved.
    /// </summary>
    public Task PlanChangedAsync(WorkDayPlan plan, CancellationToken cancellationToken) => notifier.ChangedAsync(plan, AccountsOnPlan(plan), cancellationToken);

    /// <summary>The accounts of the people who are invited, accepted or were confirmed for the plan.</summary>
    private static IReadOnlyCollection<Guid> AccountsOnPlan(WorkDayPlan plan) => plan.Members
        .Where(m => m.State is WorkDayMemberState.Invited or WorkDayMemberState.Accepted or WorkDayMemberState.ConfirmedOnBehalf)
        .Select(m => m.Employee.AccountId).OfType<Guid>().Distinct().ToList();

    /// <summary>
    /// The plan is cancelled: the people at work on it are checked out now, the assignments of today or later nobody started are removed, the others stay as the record of the work (without the link), the earliest assignment left of each person's day becomes
    /// its first (this saves what is pending, so it belongs in a transaction), and the people on the plan are told.
    /// </summary>
    public async Task ReleaseAssignmentsAsync(WorkDayPlan plan, CancellationToken cancellationToken)
    {
        await notifier.CancelledForMembersAsync(plan, AccountsOnPlan(plan), cancellationToken);
        var linked = (await assignments.ListOfPlansAsync([plan.Id], cancellationToken)).Where(a => a.WorkDayPlanId == plan.Id).ToList();
        await crewAttendance.EndPlanShiftsAsync(plan, null, new RecordRef(RecordType, plan.Id, plan.Code, plan.ZoneId), cancellationToken);
        var today = timeProvider.Today();
        var startedIds = new HashSet<Guid>();
        foreach (var day in linked.GroupBy(a => a.Date))
        {
            var ids = day.Select(a => a.EmployeeId).Distinct().ToList();
            var records = (await attendances.ListOfEmployeesAsync(ids, day.Key, cancellationToken)).ToDictionary(a => a.EmployeeId);
            foreach (var person in (await assignments.ListOfEmployeesAsync(ids, day.Key, cancellationToken)).GroupBy(a => a.EmployeeId))
            {
                startedIds.UnionWith(WorkPeriods.Started(records.GetValueOrDefault(person.Key), person).Select(p => p.Id));
            }
        }

        var promote = new List<(Guid EmployeeId, DateOnly Date)>();
        foreach (var assignment in linked)
        {
            if (startedIds.Contains(assignment.Id) || assignment.Date < today)
            {
                assignment.WorkDayPlanId = null;
                continue;
            }

            assignments.Remove(assignment);
            promote.Add((assignment.EmployeeId, assignment.Date));
            audit.Record(new AuditEntry("WorkAssignment.Removed", nameof(WorkAssignment))
            {
                RecordId = assignment.Id, RecordCode = assignment.Employee.Code, ZoneId = assignment.ZoneId, Before = Snapshot(assignment, plan), Reason = $"Kế hoạch ngày làm {plan.Code} đã hủy.",
            });
        }

        foreach (var member in plan.Members.Where(m => m.WorkAssignmentId is not null))
        {
            member.WorkAssignmentId = null;
        }

        await work.NormalizeFirstAsync(promote, cancellationToken);
    }

    // ---- Building ----

    /// <summary>The plan with its people when the caller sees it (404), may staff it (403) and it is not over (409).</summary>
    private async Task<Result<WorkDayPlan>> LoadForStaffAsync(Guid planId, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null)
        {
            return AppError.Forbidden;
        }

        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null || !WorkDayPlanAccess.MaySee(who, plan))
        {
            return AppError.NotFound;
        }

        if (!WorkDayPlanAccess.MayStaff(who, plan))
        {
            return AppError.Forbidden;
        }

        return WorkDayPlanRules.Open(plan.Status)
            ? plan
            : Refused($"Kế hoạch {plan.Code} đang ở trạng thái {WorkDayPlanRules.StatusName(plan.Status)} nên không thể chọn hay đổi nhân công.", "PLAN_CLOSED");
    }

    /// <summary>The job type the people of the plan are paid as (the one the plan stores), In Use.</summary>
    private async Task<Result<Guid>> JobOfAsync(WorkDayPlan plan, CancellationToken cancellationToken)
    {
        if (plan.Kind == WorkDayPlanKind.Other)
        {
            return plan.JobType is { StatusId: StatusIds.Usage.InUse } own ? own.Id : AppError.Conflict(UserMessages.PlanStaffingJobMissing(plan.JobType?.Name ?? "Việc khác"));
        }

        // The job type stored with the plan while it is In Use; else the one In Use that holds the kind of the plan now (a plan made before the job type was stored, or after it was replaced).
        var stored = plan.JobType;
        if (stored is { StatusId: StatusIds.Usage.InUse })
        {
            return stored.Id;
        }

        var current = await jobTypes.FindInUseByPlanKindAsync(plan.Kind, null, cancellationToken);
        return current is not null ? current.Id : AppError.Conflict(UserMessages.PlanStaffingJobMissing(stored?.Name ?? WorkDayPlanGateRules.KindName(plan.Kind)));
    }

    /// <summary>The employee profile linked to the caller's account; null for an account without one.</summary>
    private async Task<Employee?> CallerEmployeeAsync(CancellationToken cancellationToken) =>
        user.AccountId is { } accountId ? await employees.GetByAccountIdAsync(accountId, cancellationToken) : null;

    private static MyWorkDayInvitation InvitationOf(WorkDayPlan plan, WorkDayPlanMember member, DateTimeOffset now, DateOnly today) => new(
        plan.Id,
        plan.Code,
        plan.Kind,
        plan.JobType is { } job ? new WorkDayPlanJobTypeRef(job.Id, job.Name) : null,
        plan.Status,
        plan.WorkDate,
        plan.StartsAt,
        plan.ExpectedEndAt,
        new WorkDayPlanZoneRef(plan.Zone.Id, plan.Zone.Code, plan.Zone.Name),
        plan.Raft is { } raft ? new WorkDayPlanRaftRef(raft.Id, raft.Code) : null,
        new WorkDayPlanAccountRef(plan.ResponsibleAccountId, plan.ResponsibleAccount.DisplayName),
        plan.Note,
        member.State,
        member.InvitedAt,
        member.Deadline,
        member.RespondedAt,
        member.Reason,
        plan.WorkDate >= today && WorkDayPlanRules.CanAnswer(plan, member, now));

    /// <summary>409 PLAN_LOCKED: nobody new is invited or confirmed on a locked plan; open it again first.</summary>
    private static AppError? LockedRefusal(WorkDayPlan plan) => plan.Status == WorkDayPlanStatus.Locked
        ? Refused($"Kế hoạch {plan.Code} đã chốt lịch nên không mời hay xác nhận thêm người. Hãy mở lại lịch để thêm người.", "PLAN_LOCKED")
        : null;

    private static AppError PastDay(WorkDayPlan plan) =>
        Refused($"Ngày {plan.WorkDate:dd/MM/yyyy} của kế hoạch {plan.Code} đã qua nên không thể chọn hay đổi nhân công.", "PAST_DAY");

    internal static AppError Refused(string text, string reasonCode, IReadOnlyDictionary<string, object?>? details = null) =>
        AppError.Conflict(UserMessages.WorkPlanRefused(text), new Dictionary<string, object?>(details ?? new Dictionary<string, object?>()) { ["reasonCode"] = reasonCode });

    private static object Snapshot(WorkAssignment assignment, WorkDayPlan plan) => new
    {
        assignment.EmployeeId, Employee = assignment.Employee.FullName, assignment.Date, assignment.RaftId, Raft = assignment.Raft?.Code, assignment.ZoneId, Plan = plan.Code,
    };
}
