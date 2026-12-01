using OMTS.Application.Common;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit.Models;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>
/// The attendance sessions of the plan (owner decisions of 01/12/2026): opened for the check-in or the check-out by the person in charge or the Owner, on the day of a plan that is locked or has started, with
/// the position of the person who opens it; open for the minutes of the settings, extended by as many, closed early. One session is open per plan and action.
/// </summary>
public sealed partial class WorkDayPlanAttendanceService
{
    /// <summary>409 <c>SESSION_ALREADY_OPEN</c>: the plan already has an open session for the action.</summary>
    public const string SessionAlreadyOpen = "SESSION_ALREADY_OPEN";

    /// <summary>409 <c>SESSION_TOO_LONG</c>: an extension would take the session past <see cref="MaxSessionLength"/> from the moment it opened.</summary>
    public const string SessionTooLong = "SESSION_TOO_LONG";

    /// <summary>The longest a session may run from its opening, extensions included.</summary>
    public static readonly TimeSpan MaxSessionLength = TimeSpan.FromHours(4);

    private sealed record SessionOrigin(decimal? Latitude, decimal? Longitude, int? AccuracyMeters, AttendanceLocationSource? Source);

    /// <summary>
    /// Opens the session for <c>action</c> and answers it with its first code. The position is the Zalo one (<c>zaloAccessToken</c> and <c>locationToken</c>, exchanged on the server; the account must be linked to
    /// Zalo) or, on the web, <c>browserLocation</c> (kept as such, a less reliable source). Without a position the session is not opened (409 <c>LOCATION_REQUIRED</c>) unless the cooperative does not require one.
    /// 400 on Action, on Location token or Browser location for a position that is not valid; 409 <c>SESSION_ALREADY_OPEN</c> when the plan has an open session for the action; the gates of a code
    /// (<c>PLAN_NOT_LOCKED</c>, <c>PLAN_CLOSED</c>, Date) as in <see cref="IssueCodeAsync"/>; 503 when Zalo does not answer.
    /// </summary>
    public async Task<Result<AttendanceSessionOpened>> OpenSessionAsync(Guid planId, OpenAttendanceSessionRequest request, CancellationToken cancellationToken)
    {
        if (IsCheckIn(request.Action) is not { } isCheckIn)
        {
            return AppError.Invalid("Action");
        }

        var (plan, refused) = await LoadForPersonInChargeAsync(planId, requireDay: true, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (currentUser.AccountId is not { } accountId || await cooperatives.GetCurrentAsync(cancellationToken) is not { } settings)
        {
            return AppError.Forbidden;
        }

        var originResult = await OriginOfAsync(accountId, request, settings.AttendanceRequireLocation, cancellationToken);
        if (!originResult.IsSuccess)
        {
            return originResult.Error!;
        }

        var origin = originResult.Value!;
        var now = timeProvider.GetUtcNow();
        var session = new AttendanceSession
        {
            WorkDayPlanId = plan!.Id, IsCheckIn = isCheckIn, OpenedByAccountId = accountId, OpenedAt = now, ExpiresAt = now.AddMinutes(settings.AttendanceSessionMinutes),
            OriginLatitude = origin.Latitude, OriginLongitude = origin.Longitude, AccuracyMeters = origin.AccuracyMeters, LocationSource = origin.Source,
            RadiusMeters = settings.AttendanceRadiusMeters, GpsAllowanceMeters = settings.AttendanceGpsAllowanceMeters, RequireLocation = settings.AttendanceRequireLocation,
        };
        var opened = await unitOfWork.ExecuteInTransactionAsync(() => OpenCoreAsync(plan, session, now, cancellationToken), result => result.IsSuccess, cancellationToken);
        if (!opened.IsSuccess)
        {
            return opened.Error!;
        }

        return new AttendanceSessionOpened(await ViewOfAsync(plan, session, [], cancellationToken), CodeOf(plan, session));
    }

    // A session that ended without being closed is closed first, in a save of its own: the unique index allows one unclosed session, and one save does not promise the order of its statements.
    private async Task<Result<AttendanceSession>> OpenCoreAsync(WorkDayPlan plan, AttendanceSession session, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (await sessions.FindUnclosedAsync(plan.Id, session.IsCheckIn, cancellationToken) is { } existing)
        {
            if (existing.IsOpenAt(now))
            {
                return AlreadyOpen(plan, existing);
            }

            existing.ClosedAt = existing.ExpiresAt;
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        sessions.Add(session);
        audit.Record(new AuditEntry("AttendanceSession.Opened", nameof(AttendanceSession))
        {
            RecordId = session.Id, RecordCode = plan.Code, ZoneId = plan.ZoneId,
            After = new { Action = ActionName(session.IsCheckIn), session.ExpiresAt, session.RadiusMeters, session.RequireLocation, Source = session.LocationSource?.ToString(), session.AccuracyMeters },
        });
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // Another request opened the session between the read and the save.
            unitOfWork.DiscardChanges();
            return await sessions.FindUnclosedAsync(plan.Id, session.IsCheckIn, cancellationToken) is { } winner
                ? AlreadyOpen(plan, winner)
                : AppError.Conflict(UserMessages.ConcurrentUpdateByAnotherUser);
        }

        return session;
    }

    /// <summary>
    /// The open session of the plan for <paramref name="action"/> (<c>CheckIn</c> or <c>CheckOut</c>), for the person in charge or the Owner: who scanned (name, time, distance) and the scans it refused (name, phone, reason,
    /// distance), newest first, with the current code while the session is open. One that ended but was not closed is answered too, with <c>isOpen</c> false. 404 when the plan has none.
    /// </summary>
    public async Task<Result<AttendanceSessionLive>> GetSessionAsync(Guid planId, string? action, CancellationToken cancellationToken)
    {
        if (IsCheckIn(action) is not { } isCheckIn)
        {
            return AppError.Invalid("Action");
        }

        var (plan, refused) = await LoadForPersonInChargeAsync(planId, requireDay: false, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (await sessions.FindUnclosedAsync(plan!.Id, isCheckIn, cancellationToken) is not { } session)
        {
            return AppError.NotFound;
        }

        var attempts = await sessions.ListOfSessionAsync(session.Id, cancellationToken);
        var open = session.IsOpenAt(timeProvider.GetUtcNow()) && ClosedRefusal(plan) is null;
        var scanned = attempts.Where(a => a.Outcome == AttendanceScanOutcome.Accepted).OrderByDescending(a => a.At)
            .Select(a => new AttendanceScannedPerson(a.Id, a.EmployeeId, a.Employee.Code, a.Employee.FullName, a.At, a.DistanceMeters)).ToList();
        var refusedScans = attempts.Where(a => a.Outcome == AttendanceScanOutcome.Refused).OrderByDescending(a => a.At)
            .Select(a => new AttendanceRefusedScan(
                a.Id, a.EmployeeId, a.Employee.Code, a.Employee.FullName, a.Employee.PhoneNumber, a.At, a.ReasonCode ?? string.Empty, AttendanceScanReasons.Label(a.ReasonCode), a.DistanceMeters)).ToList();
        return new AttendanceSessionLive(await ViewOfAsync(plan, session, attempts, cancellationToken), open ? CodeOf(plan, session) : null, scanned, refusedScans);
    }

    /// <summary>
    /// Lengthens the session by the session minutes of the settings, from its end or from now when it has ended without being closed. 409 <c>SESSION_CLOSED</c> for a session that was closed, <c>SESSION_TOO_LONG</c> when the new end would be more than 4 hours after it opened; the gates of a code
    /// as in <see cref="IssueCodeAsync"/>.
    /// </summary>
    public async Task<Result<AttendanceSessionView>> ExtendSessionAsync(Guid planId, Guid sessionId, CancellationToken cancellationToken)
    {
        var (plan, session, refused) = await LoadSessionAsync(planId, sessionId, requireDay: true, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (session!.ClosedAt is not null)
        {
            return SessionEnded(plan!, session);
        }

        if (await cooperatives.GetCurrentAsync(cancellationToken) is not { } settings)
        {
            return AppError.NotFound;
        }

        var now = timeProvider.GetUtcNow();
        var before = session.ExpiresAt;
        var extended = (session.ExpiresAt > now ? session.ExpiresAt : now).AddMinutes(settings.AttendanceSessionMinutes);
        if (extended > session.OpenedAt + MaxSessionLength)
        {
            return WorkDayPlanStaffingService.Refused(
                "Phiên điểm danh đã kéo dài tối đa 4 giờ. Hãy đóng phiên rồi mở phiên mới.", SessionTooLong,
                new Dictionary<string, object?> { ["planId"] = plan!.Id, ["planCode"] = plan.Code, ["sessionId"] = session.Id, ["maxHours"] = (int)MaxSessionLength.TotalHours });
        }

        session.ExpiresAt = extended;
        audit.Record(new AuditEntry("AttendanceSession.Extended", nameof(AttendanceSession))
        {
            RecordId = session.Id, RecordCode = plan!.Code, ZoneId = plan.ZoneId, Before = new { ExpiresAt = before }, After = new { session.ExpiresAt },
        });
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return await ViewOfAsync(plan, session, null, cancellationToken);
    }

    /// <summary>Closes the session at once, so its code is dead. Closing a closed session changes nothing. Allowed whatever the day or the status of the plan.</summary>
    public async Task<Result<AttendanceSessionView>> CloseSessionAsync(Guid planId, Guid sessionId, CancellationToken cancellationToken)
    {
        var (plan, session, refused) = await LoadSessionAsync(planId, sessionId, requireDay: false, cancellationToken);
        if (refused is not null)
        {
            return refused;
        }

        if (session!.ClosedAt is null)
        {
            session.ClosedAt = timeProvider.GetUtcNow();
            audit.Record(new AuditEntry("AttendanceSession.Closed", nameof(AttendanceSession)) { RecordId = session.Id, RecordCode = plan!.Code, ZoneId = plan.ZoneId });
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return await ViewOfAsync(plan!, session, null, cancellationToken);
    }

    private async Task<(WorkDayPlan? Plan, AttendanceSession? Session, AppError? Refused)> LoadSessionAsync(Guid planId, Guid sessionId, bool requireDay, CancellationToken cancellationToken)
    {
        var (plan, refused) = await LoadForPersonInChargeAsync(planId, requireDay, cancellationToken);
        if (refused is not null)
        {
            return (null, null, refused);
        }

        var session = await sessions.GetAsync(sessionId, cancellationToken);
        return session is null || session.WorkDayPlanId != plan!.Id ? (null, null, AppError.NotFound) : (plan, session, null);
    }

    /// <summary>The position of the person who opens a session: Zalo (exchanged on the server), else the browser's; none only when the cooperative does not require one.</summary>
    private async Task<Result<SessionOrigin>> OriginOfAsync(Guid accountId, OpenAttendanceSessionRequest request, bool requireLocation, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.ZaloAccessToken) || !string.IsNullOrWhiteSpace(request.LocationToken))
        {
            var resolved = await location.ResolveAsync(accountId, request.ZaloAccessToken, request.LocationToken, cancellationToken);
            return resolved.Status switch
            {
                ResolvedLocationStatus.Found => new SessionOrigin(AttendanceLocationRules.RoundCoordinate(resolved.Latitude), AttendanceLocationRules.RoundCoordinate(resolved.Longitude), null, AttendanceLocationSource.Zalo),
                ResolvedLocationStatus.Unavailable => new AppError(ErrorKind.ServiceUnavailable, UserMessages.ServiceNotResponding("Zalo")),
                _ => AppError.Invalid(LocationField),
            };
        }

        if (request.BrowserLocation is { } browser)
        {
            return browser is { Lat: >= -90 and <= 90, Lng: >= -180 and <= 180 } && browser.Accuracy is null or >= 0 and <= 100_000
                ? new SessionOrigin(AttendanceLocationRules.RoundCoordinate(browser.Lat!.Value), AttendanceLocationRules.RoundCoordinate(browser.Lng!.Value), browser.Accuracy is { } accuracy ? (int)Math.Ceiling(accuracy) : null, AttendanceLocationSource.Browser)
                : AppError.Invalid("Browser location");
        }

        return requireLocation
            ? WorkDayPlanStaffingService.Refused("Cần vị trí của bạn để mở điểm danh. Hãy bật định vị rồi thử lại.", AttendanceScanReasons.LocationRequired)
            : new SessionOrigin(null, null, null, null);
    }

    private static AppError AlreadyOpen(WorkDayPlan plan, AttendanceSession session) => WorkDayPlanStaffingService.Refused(
        "Đã có phiên điểm danh đang mở cho kế hoạch này.", SessionAlreadyOpen,
        new Dictionary<string, object?> { ["planId"] = plan.Id, ["planCode"] = plan.Code, ["sessionId"] = session.Id, ["expiresAt"] = session.ExpiresAt });

    /// <param name="attempts">The scans of the session when the caller has read them; read here when null.</param>
    private async Task<AttendanceSessionView> ViewOfAsync(WorkDayPlan plan, AttendanceSession session, IReadOnlyList<AttendanceScanAttempt>? attempts, CancellationToken cancellationToken)
    {
        attempts ??= await sessions.ListOfSessionAsync(session.Id, cancellationToken);
        var names = await accounts.GetDisplayNamesAsync([session.OpenedByAccountId], cancellationToken);
        var now = timeProvider.GetUtcNow();
        var minutes = (await cooperatives.GetCurrentAsync(cancellationToken))?.AttendanceSessionMinutes;
        var isOpen = session.IsOpenAt(now);
        var canExtend = isOpen && minutes is { } m && session.ExpiresAt.AddMinutes(m) <= session.OpenedAt + MaxSessionLength;
        return new AttendanceSessionView(
            session.Id, plan.Id, plan.Code, ActionName(session.IsCheckIn), session.OpenedAt, session.ExpiresAt, session.ClosedAt, isOpen,
            names.GetValueOrDefault(session.OpenedByAccountId), session.LocationSource?.ToString(), session.AccuracyMeters, session.RadiusMeters, session.GpsAllowanceMeters, session.RequireLocation,
            plan.Members.Count(m => m.IsConfirmed), attempts.Count(a => a.Outcome == AttendanceScanOutcome.Accepted), canExtend,
            AttendanceLocationRules.AllowedMeters(session.RadiusMeters, session.AccuracyMeters, session.GpsAllowanceMeters));
    }
}
