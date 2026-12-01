using OMTS.Application.Common;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Labor;
using OMTS.Application.Features.Labor.Work;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// Điểm danh theo kế hoạch ngày làm (owner decisions of 29/11/2026 and 01/12/2026), in place of the employee's own QR code of LABOR-07 on the Mini App: the person in charge of the plan, or the Owner, opens an
/// attendance session for the check-in or for the check-out of the day at the place of the work (<c>.Sessions.cs</c>) and shows its QR code; each confirmed person of the plan scans it, and the server checks
/// the code, the session, the position and the device before it records the time. The time is recorded as LABOR-04 records it: today only, not in a locked pay period, the two times in order, a check-in only
/// once the plan has its people. Every scan that gets as far as a session is kept (<see cref="AttendanceScanAttempt"/>), accepted or refused. The person in charge also records it by hand for a person who cannot scan.
/// </summary>
public sealed partial class WorkDayPlanAttendanceService(
    IWorkDayPlanRepository plans,
    IWorkAssignmentRepository assignments,
    WorkDayPlanAccess access,
    WorkDayPlanViews views,
    AttendanceRecordingService recording,
    IPlanAttendanceCodes codes,
    IEmployeeRepository employees,
    ICurrentEmployee currentEmployee,
    ICurrentUser currentUser,
    TimeProvider timeProvider,
    IAttendanceSessionRepository sessions,
    ICooperativeRepository cooperatives,
    AttendanceLocationResolver location,
    IAccountRepository accounts,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    IAttendanceDeviceHasher deviceHasher,
    IAttendanceScanThrottle throttle)
{
    public const string CheckInAction = "CheckIn";
    public const string CheckOutAction = "CheckOut";

    /// <summary>The field a scan of a code that is not one of a plan, or no longer current, names.</summary>
    public const string CodeField = "QR code";

    /// <summary>The field a scan, or a time recorded by hand, names for a person who is not confirmed on the plan.</summary>
    public const string MemberField = "Plan member";

    /// <summary>The field a scan names when it carries no device id.</summary>
    public const string DeviceField = "Device ID";

    /// <summary>The field a session names for a position that is not valid.</summary>
    public const string LocationField = "Location token";

    /// <summary>The field a time recorded by hand names when it needs a reason.</summary>
    public const string ReasonField = "Reason";

    /// <summary>409 <c>NO_OPEN_SESSION</c>: nobody opened an attendance session for the action, so there is no code to show.</summary>
    public const string NoOpenSession = "NO_OPEN_SESSION";

    private const int MaxDeviceIdLength = 200;

    /// <summary>
    /// A new code for <paramref name="action"/> (<c>CheckIn</c> or <c>CheckOut</c>) of the open session of the plan, for the person in charge of the plan or the Owner, on the day of a plan that is locked ("Đã chốt") or has
    /// started. 400 on Action for another action, on Date (today only) on another day, 409 MSG-GEN-09 <c>PLAN_NOT_LOCKED</c> on a plan not locked yet, <c>PLAN_CLOSED</c> on a plan that is over,
    /// <c>NO_OPEN_SESSION</c> when no session was opened, <c>SESSION_CLOSED</c> when it ended or was closed. A plan short of people is no reason to refuse.
    /// </summary>
    public async Task<Result<PlanAttendanceCodeView>> IssueCodeAsync(Guid planId, string? action, CancellationToken cancellationToken)
    {
        if (IsCheckIn(action) is not { } isCheckIn)
        {
            return AppError.Invalid("Action");
        }

        var (plan, refused) = await LoadForPersonInChargeAsync(planId, requireDay: true, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var session = await sessions.FindUnclosedAsync(plan!.Id, isCheckIn, cancellationToken);
        if (session is null)
        {
            return WorkDayPlanStaffingService.Refused(
                "Chưa mở điểm danh. Hãy mở phiên điểm danh trước.", NoOpenSession, new Dictionary<string, object?> { ["planId"] = plan.Id, ["planCode"] = plan.Code });
        }

        if (!session.IsOpenAt(timeProvider.GetUtcNow()))
        {
            return SessionEnded(plan, session);
        }

        return CodeOf(plan, session);
    }

    /// <summary>
    /// The caller scanned a code: the check-in or the check-out it stands for is recorded for the caller, who must be a confirmed person of its plan, while the session of the code is open and the caller is near enough to the
    /// point of the session (the radius plus the accuracy of the position, or the GPS allowance when it has none; the position is exchanged on the server from the Zalo token of the Zalo user the caller account is linked
    /// to) on a device that has not recorded another person in the session. The caller is the employee of the employee app token, or the employee profile linked to the account of the Mini App
    /// (Employee.AccountId); 403 for an account with no profile; 429 after too many scans in a minute.
    /// 400 MSG-LABOR-13 on QR code for a code that is not genuine or has expired, 400 on Device ID without a device, on Plan member for a person not confirmed on the plan; 409 MSG-GEN-09 with a <c>reasonCode</c>:
    /// <c>LOCATION_REQUIRED</c> (also for an account with no Zalo link), <c>TOO_FAR</c> (with <c>distanceMeters</c>), <c>DEVICE_USED</c>, <c>SESSION_CLOSED</c>, and <c>STILL_CHECKED_IN</c>, <c>WRONG_PLAN</c> as LABOR-04 answers.
    /// A refusal kept with the scan carries <c>scanAttemptId</c> and a <c>requestDraft</c> the Mini App turns into a request for the time (<see cref="AttendanceRequestDraft"/>). 503 when Zalo does not answer.
    /// </summary>
    public async Task<Result<PlanAttendanceScanned>> ScanAsync(ScanPlanAttendance entry, CancellationToken cancellationToken)
    {
        if (await CallerEmployeeAsync(cancellationToken) is not { } employeeId)
        {
            return AppError.Forbidden;
        }

        if (!throttle.TryAcquire(employeeId))
        {
            return new AppError(ErrorKind.TooManyRequests, UserMessages.TooManyRequests);
        }

        if (codes.Read(entry.Code) is not { } content || await plans.GetForEditAsync(content.PlanId, cancellationToken) is not { } plan
            || await sessions.GetAsync(content.SessionId, cancellationToken) is not { } session || session.WorkDayPlanId != plan.Id || session.IsCheckIn != content.IsCheckIn)
        {
            return NotRecognized;
        }

        if (ClosedRefusal(plan) is { } closed)
        {
            return closed;
        }

        var deviceId = entry.DeviceId?.Trim();
        if (string.IsNullOrEmpty(deviceId) || deviceId.Length > MaxDeviceIdLength)
        {
            return AppError.Invalid(DeviceField);
        }

        // The position is exchanged with Zalo here, once and before the transaction: the token works once, and a transaction must not wait for a call to another service. The position of a member is
        // looked for whatever becomes of the scan, so a refusal (a code that expired, a session that closed) keeps the distance too.
        var member = plan.Members.FirstOrDefault(m => m.EmployeeId == employeeId && m.IsConfirmed);
        var assignment = await AssignmentOfAsync(member, cancellationToken);
        var resolved = assignment is null ? null : await ResolveLocationAsync(employeeId, entry, cancellationToken);
        var scan = new ScanInput(employeeId, plan, session, content, assignment, resolved, deviceHasher.Hash(deviceId));
        var outcome = await unitOfWork.ExecuteInTransactionAsync(() => ScanCoreAsync(scan, cancellationToken), result => result.Commit, cancellationToken);
        if (outcome.KeepAfterRollback is { } lost)
        {
            // The transaction is rolled back with the time of the scan that lost the race for the device; the refusal is kept on its own.
            sessions.Add(lost);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return outcome.Result;
    }

    private sealed record ScanInput(
        Guid EmployeeId, WorkDayPlan Plan, AttendanceSession Session, PlanAttendanceCodeContent Content, WorkAssignment? Assignment, ResolvedLocation? Location, string DeviceHash);

    /// <summary>The answer of a scan and whether what it saved (a refused scan is saved, to be read later) is committed; <paramref name="KeepAfterRollback"/> is a refusal to save once the transaction was rolled back.</summary>
    private sealed record ScanOutcome(Result<PlanAttendanceScanned> Result, bool Commit, AttendanceScanAttempt? KeepAfterRollback = null);

    /// <summary>Why the position of a scan is not good enough: <paramref name="Reason"/> is the code kept with the scan, null when nothing is kept (Zalo did not answer).</summary>
    private sealed record LocationRefusal(string? Reason, AppError Error);

    /// <summary>The position of the scan from its Zalo tokens; the caller account must be linked to Zalo (see <see cref="AttendanceLocationResolver"/>).</summary>
    private async Task<ResolvedLocation> ResolveLocationAsync(Guid employeeId, ScanPlanAttendance entry, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(entry.ZaloAccessToken) || string.IsNullOrWhiteSpace(entry.LocationToken))
        {
            return ResolvedLocation.Missing;
        }

        var accountId = (await employees.GetByIdAsync(employeeId, cancellationToken))?.AccountId;
        return await location.ResolveAsync(accountId, entry.ZaloAccessToken, entry.LocationToken, cancellationToken);
    }

    private async Task<ScanOutcome> ScanCoreAsync(ScanInput scan, CancellationToken cancellationToken)
    {
        var (employeeId, plan, session, content, assignment, resolved, deviceHash) = scan;
        var now = timeProvider.GetUtcNow();
        var attempt = new AttendanceScanAttempt
        {
            SessionId = session.Id, WorkDayPlanId = plan.Id, IsCheckIn = session.IsCheckIn, Date = plan.WorkDate, EmployeeId = employeeId, At = now, DeviceHash = deviceHash,
            Outcome = AttendanceScanOutcome.Refused, ZaloUserId = resolved?.ZaloUserId,
        };
        if (resolved is { Status: ResolvedLocationStatus.Found })
        {
            // The distance is worked out from the exact positions; only a rounded position is kept.
            if (session.OriginLatitude is { } originLat && session.OriginLongitude is { } originLng)
            {
                attempt.DistanceMeters = AttendanceLocationRules.DistanceMeters(originLat, originLng, resolved.Latitude, resolved.Longitude);
            }

            (attempt.Latitude, attempt.Longitude) = (AttendanceLocationRules.RoundCoordinate(resolved.Latitude), AttendanceLocationRules.RoundCoordinate(resolved.Longitude));
        }

        if (content.Expired)
        {
            return await RefuseAsync(attempt, AttendanceScanReasons.CodeExpired, WithRefusal(NotRecognized, attempt, plan, AttendanceScanReasons.CodeExpired), cancellationToken);
        }

        if (!session.IsOpenAt(now))
        {
            return await RefuseAsync(attempt, AttendanceScanReasons.SessionClosed, WithRefusal(SessionEnded(plan, session), attempt, plan, AttendanceScanReasons.SessionClosed), cancellationToken);
        }

        if (assignment is null)
        {
            // Someone who is not on the plan has no cell on the sheet to mark and nothing to ask for: the scan is kept, the answer is the one of old.
            return await RefuseAsync(attempt, AttendanceScanReasons.NotMember, AppError.Invalid(MemberField, "You are not a confirmed person of this work-day plan."), cancellationToken);
        }

        if (Locate(session, resolved!, attempt) is { } failed)
        {
            return failed.Reason is null
                ? new ScanOutcome(failed.Error, Commit: false)
                : await RefuseAsync(attempt, failed.Reason, WithRefusal(failed.Error, attempt, plan, failed.Reason), cancellationToken);
        }

        if (await sessions.DeviceUsedByAnotherAsync(session.Id, deviceHash, employeeId, cancellationToken))
        {
            return await RefuseAsync(attempt, AttendanceScanReasons.DeviceUsed, WithRefusal(DeviceUsed(), attempt, plan, AttendanceScanReasons.DeviceUsed), cancellationToken);
        }

        // A plan with a work shift takes the check-in by its code only inside the check-in window of the shift; a check-out and a time recorded by hand are never refused for it.
        if (session.IsCheckIn && WorkShiftRules.CheckInRefusal(plan, now) is { } outside)
        {
            return new ScanOutcome(outside, Commit: false);
        }

        var recorded = await recording.RecordOnPlanAsync(assignment, session.IsCheckIn, AttendanceMethod.PlanCode, cancellationToken);
        if (!recorded.IsSuccess)
        {
            return new ScanOutcome(recorded.Error!, Commit: false);
        }

        attempt.Outcome = AttendanceScanOutcome.Accepted;
        sessions.Add(attempt);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // Two scans from one device reached the database together and the other recorded first: nothing of this one stays but the refusal, which is saved after the rollback.
            unitOfWork.DiscardChanges();
            var lost = new AttendanceScanAttempt
            {
                SessionId = attempt.SessionId, WorkDayPlanId = attempt.WorkDayPlanId, IsCheckIn = attempt.IsCheckIn, Date = attempt.Date, EmployeeId = attempt.EmployeeId, At = attempt.At,
                Latitude = attempt.Latitude, Longitude = attempt.Longitude, DistanceMeters = attempt.DistanceMeters, DeviceHash = attempt.DeviceHash, ZaloUserId = attempt.ZaloUserId,
                Outcome = AttendanceScanOutcome.Refused, ReasonCode = AttendanceScanReasons.DeviceUsed,
            };
            return new ScanOutcome(WithRefusal(DeviceUsed(), lost, plan, AttendanceScanReasons.DeviceUsed), Commit: false, lost);
        }

        var (attendance, message, recordedAt) = recorded.Value!;
        var at = recordedAt ?? (session.IsCheckIn ? attendance.CheckInAt!.Value : attendance.CheckOutAt!.Value);
        return new ScanOutcome(
            new PlanAttendanceScanned(plan.Id, plan.Code, ActionName(session.IsCheckIn), at, message.Text, message.Code, WorkDayPlanRules.ShortWarning(plan), attempt.DistanceMeters), Commit: true);
    }

    /// <summary>
    /// The refusal when the session needs the position of the scan and it is missing (no Zalo link, a token that is not the linked user's, none sent) or too far from the point of the session; null when the scan
    /// may go on. A position Zalo could not give because it did not answer is a service error, nothing is kept.
    /// </summary>
    private static LocationRefusal? Locate(AttendanceSession session, ResolvedLocation resolved, AttendanceScanAttempt attempt)
    {
        // A session that did not need the position keeps it as evidence when the scan gave one.
        if (!session.RequireLocation)
        {
            return null;
        }

        if (resolved.Status == ResolvedLocationStatus.Unavailable)
        {
            return new LocationRefusal(null, new AppError(ErrorKind.ServiceUnavailable, UserMessages.ServiceNotResponding("Zalo")));
        }

        if (resolved.Status != ResolvedLocationStatus.Found)
        {
            return new LocationRefusal(
                AttendanceScanReasons.LocationRequired,
                WorkDayPlanStaffingService.Refused(
                    "Không lấy được vị trí của bạn. Hãy bật định vị cho Zalo rồi quét lại, hoặc gửi yêu cầu chấm công.", AttendanceScanReasons.LocationRequired));
        }

        if (attempt.DistanceMeters is { } distance && !AttendanceLocationRules.IsWithin(distance, session.RadiusMeters, session.AccuracyMeters, session.GpsAllowanceMeters))
        {
            var allowed = AttendanceLocationRules.AllowedMeters(session.RadiusMeters, session.AccuracyMeters, session.GpsAllowanceMeters);
            return new LocationRefusal(
                AttendanceScanReasons.TooFar,
                WorkDayPlanStaffingService.Refused(
                    $"Bạn đang cách điểm điểm danh {distance} m (cho phép {allowed} m). Hãy lại gần hơn hoặc gửi yêu cầu chấm công.", AttendanceScanReasons.TooFar,
                    new Dictionary<string, object?> { ["allowedMeters"] = allowed }));
        }

        return null;
    }

    /// <summary>Keeps the refused scan and answers with its refusal; what is kept is committed although the answer is an error.</summary>
    private async Task<ScanOutcome> RefuseAsync(AttendanceScanAttempt attempt, string reason, AppError error, CancellationToken cancellationToken)
    {
        attempt.Outcome = AttendanceScanOutcome.Refused;
        attempt.ReasonCode = reason;
        sessions.Add(attempt);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return new ScanOutcome(error, Commit: true);
    }

    /// <summary>The refusal with what the Mini App needs to send a request for the time instead: the id of the kept scan, its reason, the distance when it is known and the draft of the request.</summary>
    private static AppError WithRefusal(AppError error, AttendanceScanAttempt attempt, WorkDayPlan plan, string reason)
    {
        var details = new Dictionary<string, object?>(error.Details ?? new Dictionary<string, object?>())
        {
            ["reasonCode"] = reason,
            ["scanAttemptId"] = attempt.Id,
            ["requestDraft"] = DraftOf(attempt, plan, reason),
        };
        if (attempt.DistanceMeters is { } distance)
        {
            details["distanceMeters"] = distance;
        }

        return error with { Details = details };
    }

    private static AttendanceRequestDraft DraftOf(AttendanceScanAttempt attempt, WorkDayPlan plan, string reason)
    {
        var where = attempt.DistanceMeters is { } distance ? $" (cách điểm điểm danh {distance} m)" : string.Empty;
        return new AttendanceRequestDraft(
            attempt.IsCheckIn ? nameof(EmployeeRequestType.MissedCheckIn) : nameof(EmployeeRequestType.MissedCheckOut), BusinessClock.ToBusinessDate(attempt.At),
            BusinessClock.Format(attempt.At)[..5], attempt.Id, plan.Id, plan.Code, reason,
            $"Tôi có mặt làm việc ở {plan.Code} nhưng không chấm công được: {AttendanceScanReasons.Label(reason).ToLowerInvariant()}{where}. Lý do: ", attempt.DistanceMeters);
    }

    /// <summary>
    /// The person in charge of the plan, or the Owner, records the check-in or the check-out of a confirmed person by hand (Manual), for a person who cannot scan. After a refused scan of the same person for the same
    /// action a reason is required (400 on Reason otherwise); it is kept with the time. Answers the plan, with the times of its people.
    /// </summary>
    public async Task<Result<WorkDayPlanItem>> RecordForMemberAsync(Guid planId, Guid memberId, bool isCheckIn, string? reason, CancellationToken cancellationToken)
    {
        var (plan, refused) = await LoadForPersonInChargeAsync(planId, requireDay: true, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        var member = plan!.Members.FirstOrDefault(m => m.Id == memberId);
        if (member is null)
        {
            return AppError.NotFound;
        }

        if (await AssignmentOfAsync(member.IsConfirmed ? member : null, cancellationToken) is not { } assignment)
        {
            return AppError.Invalid(MemberField, "The person is not confirmed on this work-day plan.");
        }

        var note = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var scanRefused = (await sessions.ListRefusedOfPlanAsync(member.EmployeeId, plan.Id, cancellationToken)).Any(a => a.IsCheckIn == isCheckIn && AttendanceScanReasons.IsSuspicious(a.ReasonCode));
        if (note is null && scanRefused || note is { Length: > WorkRules.MaxReason })
        {
            return AppError.Invalid(ReasonField);
        }

        var recorded = await recording.RecordOnPlanAsync(assignment, isCheckIn, AttendanceMethod.Manual, cancellationToken, note);
        return recorded.IsSuccess ? await views.DetailAsync(plan, cancellationToken) : recorded.Error!;
    }

    private async Task<Guid?> CallerEmployeeAsync(CancellationToken cancellationToken) =>
        currentEmployee.EmployeeId
        ?? (currentUser.AccountId is { } accountId ? (await employees.GetByAccountIdAsync(accountId, cancellationToken))?.Id : null);

    private static AppError NotRecognized => new(ErrorKind.Validation, WorkMessages.QrCodeNotRecognized, new Dictionary<string, object?> { ["field"] = CodeField });

    private static AppError DeviceUsed() => WorkDayPlanStaffingService.Refused("Điện thoại này đã chấm công cho người khác trong phiên điểm danh này.", AttendanceScanReasons.DeviceUsed);

    private static string ActionName(bool isCheckIn) => isCheckIn ? CheckInAction : CheckOutAction;

    private static bool? IsCheckIn(string? action) =>
        string.Equals(action, CheckInAction, StringComparison.OrdinalIgnoreCase) ? true
        : string.Equals(action, CheckOutAction, StringComparison.OrdinalIgnoreCase) ? false
        : null;

    /// <summary>409 SESSION_CLOSED: the session ended, or was closed by the person in charge.</summary>
    private static AppError SessionEnded(WorkDayPlan plan, AttendanceSession session) => WorkDayPlanStaffingService.Refused(
        "Phiên điểm danh đã đóng hoặc hết giờ. Hãy báo người phụ trách mở lại.", AttendanceScanReasons.SessionClosed,
        new Dictionary<string, object?> { ["planId"] = plan.Id, ["planCode"] = plan.Code, ["sessionId"] = session.Id });

    private PlanAttendanceCodeView CodeOf(WorkDayPlan plan, AttendanceSession session)
    {
        var code = codes.Issue(plan.Id, session.Id, session.IsCheckIn);
        return new PlanAttendanceCodeView(
            plan.Id, plan.Code, ActionName(session.IsCheckIn), code.Code, code.ExpiresAt, (int)IPlanAttendanceCodes.Lifetime.TotalSeconds, session.Id, session.ExpiresAt);
    }

    // The plan for its person in charge or the Owner: another caller who sees the plan gets 403, one who does not see it 404. The day and status gate is for what changes something.
    private async Task<(WorkDayPlan? Plan, AppError? Refused)> LoadForPersonInChargeAsync(Guid planId, bool requireDay, CancellationToken cancellationToken)
    {
        var who = await access.CurrentAsync(cancellationToken);
        if (who is null)
        {
            return (null, AppError.Forbidden);
        }

        var plan = await plans.GetForEditAsync(planId, cancellationToken);
        if (plan is null)
        {
            return (null, AppError.NotFound);
        }

        if (!WorkDayPlanAccess.MayTakeAttendance(who, plan))
        {
            return (null, WorkDayPlanAccess.MaySee(who, plan) ? AppError.Forbidden : AppError.NotFound);
        }

        return (plan, requireDay ? ClosedRefusal(plan) : null);
    }

    // Attendance is taken on the day of the plan, once its team is locked ("Đã chốt") or it has started; being short of people does not matter.
    private AppError? ClosedRefusal(WorkDayPlan plan) =>
        plan.WorkDate != timeProvider.Today() ? AppError.Invalid("Date (today only)")
        : WorkDayPlanAccess.TakesAttendance(plan.Status) ? null
        : WorkDayPlanRules.AcceptsPeople(plan.Status)
            ? WorkDayPlanGateRules.NotLocked(plan)
            : AppError.Conflict(UserMessages.WrongStatus("Work day plan", plan.Status.ToString()));

    private async Task<WorkAssignment?> AssignmentOfAsync(WorkDayPlanMember? member, CancellationToken cancellationToken) =>
        member?.WorkAssignmentId is { } id ? await assignments.GetAsync(id, cancellationToken) : null;
}
