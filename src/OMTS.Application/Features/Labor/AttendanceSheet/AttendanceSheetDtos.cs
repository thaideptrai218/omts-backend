using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor.AttendanceSheet;

/// <summary>
/// How a card of the attendance sheet stands. <see cref="Complete"/>: a check-in and a check-out. <see cref="Missing"/>: one of the two is missing. <see cref="NotChecked"/>: the work-day plan
/// has started and nobody checked in. <see cref="ExcusedLeave"/> / <see cref="UnexcusedLeave"/>: marked as not working. <see cref="Upcoming"/>: planned and not started.
/// </summary>
public enum SheetStatus
{
    Complete,
    Missing,
    NotChecked,
    ExcusedLeave,
    UnexcusedLeave,
    Upcoming,
}

/// <summary>
/// One employee on one day on one work-day plan, or on the day itself (no plan: an attendance record or leave with no plan).
/// <see cref="Cong"/> and <see cref="Minutes"/> are the plan's share of the day, worked out as payroll works the day out (hours, break and rounding of the attendance settings, then the công table);
/// zero while the day is incomplete.
/// </summary>
public sealed record SheetCard(
    string Key,
    Guid EmployeeId,
    DateOnly Date,
    Guid? PlanId,
    string? PlanCode,
    WorkDayPlanKind? PlanKind,
    string Job,
    string? RaftCode,
    Guid? ZoneId,
    string? ShiftName,
    string? PlanNote,
    DateTimeOffset? PlannedStart,
    DateTimeOffset? PlannedEnd,
    DateTimeOffset? CheckInAt,
    DateTimeOffset? CheckOutAt,
    SheetStatus Status,
    decimal Cong,
    int Minutes)
{
    /// <summary>The reason written with the absence mark, if the card is a mark.</summary>
    public string? AbsenceReason { get; init; }

    /// <summary>Who worked in place of the absent employee.</summary>
    public Guid? SubstituteEmployeeId { get; init; }
    public string? SubstituteName { get; init; }

    /// <summary>The leave comes from an approved request (and not from a mark on the sheet).</summary>
    public bool FromRequest { get; init; }

    /// <summary>How the check-in and the check-out were recorded: <c>QR</c>, <c>Manual</c>, <c>Request</c>, <c>Correction</c> or <c>CrewStart</c>; null while the time is missing.</summary>
    public string? CheckInMethod { get; init; }
    public string? CheckOutMethod { get; init; }

    /// <summary>The scan behind the check-in and the check-out (distance, where the session got its position, device, who opened the session), when the time was scanned or an approved request answers a refused scan.</summary>
    public AttendanceEvidence? CheckInEvidence { get; init; }
    public AttendanceEvidence? CheckOutEvidence { get; init; }

    /// <summary>"Nghi vấn": a scan for this person and plan on this day was refused (location missing, too far, device used for someone else, session closed, code expired), whatever recorded the time after it.</summary>
    public bool Suspicious { get; init; }

    /// <summary>The refused scans that make the card suspicious, oldest first.</summary>
    public IReadOnlyList<RefusedScanView> RefusedScans { get; init; } = [];
}

/// <param name="Status">The status of the day as one colour: the worst of its cards (Missing, then NotChecked, then Complete, then the leaves, then Upcoming); null with no card.</param>
public sealed record SheetDay(DateOnly Date, IReadOnlyList<SheetCard> Cards, decimal Cong, int Minutes, SheetStatus? Status);

/// <param name="Cong">The công of the period, the sum of its days: what the payroll of a per-shift employee counts for the same days.</param>
/// <param name="Minutes">The paid minutes of the period (break taken off, rounded down per job and day, as payroll does).</param>
public sealed record SheetEmployee(
    Guid Id,
    string? Code,
    string Name,
    EmployeeType Type,
    string? PhoneNumber,
    string? PhotoUrl,
    IReadOnlyList<SheetDay> Days,
    decimal Cong,
    int Minutes)
{
    public decimal Hours => Math.Round(Minutes / 60m, 2, MidpointRounding.AwayFromZero);
}

/// <param name="AwaitingRequests">The requests Awaiting review among the employees the caller sees: the badge of the review button.</param>
public sealed record AttendanceSheetView(DateOnly From, DateOnly To, IReadOnlyList<SheetEmployee> Employees, int AwaitingRequests);

/// <summary>A person of a work-day plan, for the choice of who worked in place of an absent member.</summary>
public sealed record SheetPerson(Guid EmployeeId, string? Code, string Name, string State);

// ---- Writing ----

/// <summary>What a card is set to: the person worked (with the times), or was absent.</summary>
public enum SheetMark
{
    Present,
    ExcusedLeave,
    UnexcusedLeave,
}

/// <param name="PlanId">The plan of the card; null for the day card.</param>
/// <param name="CheckIn">Business time of the day, <c>HH:mm</c>; a check-out at or before it is on the next day.</param>
/// <param name="Reason">Required when the times differ from the ones the plan expects, and for a day without a plan; kept as the reason of the correction. For an absence it is the note.</param>
/// <param name="SubstituteEmployeeId">Only for an absence: who worked in place of the employee, one of the people of the plan.</param>
public sealed record MarkCardRequest(
    Guid? EmployeeId, DateOnly? Date, Guid? PlanId, SheetMark? Mark, string? CheckIn, string? CheckOut, string? Reason, Guid? SubstituteEmployeeId);

public sealed record BulkMarkItem(Guid? EmployeeId, DateOnly? Date, Guid? PlanId);

/// <param name="Items">One to 100 cards; all or none is saved.</param>
public sealed record BulkMarkRequest(IReadOnlyList<BulkMarkItem>? Items, string? CheckIn, string? CheckOut, string? Reason);

/// <summary>Hủy chấm công: the check-in and check-out of the day, or the absence mark of the card, are removed.</summary>
public sealed record ClearCardRequest(Guid? EmployeeId, DateOnly? Date, Guid? PlanId);

/// <summary>Chuyển sang KNL khác: from <paramref name="At"/> (default: now) the employee works on <paramref name="ToPlanId"/>, so the hours of the day are shared between the plans.</summary>
public sealed record MoveCardRequest(Guid? EmployeeId, DateOnly? Date, Guid? ToPlanId, string? At);

/// <param name="Message">MSG-GEN-05.</param>
public sealed record SheetCardSaved(string Message, string MessageCode);

// ---- History ----

/// <param name="Method">Qr, Manual, Request, Correction, PlanCode, CrewStart or null (a leave mark).</param>
public sealed record SheetHistoryEntry(
    Guid Id, DateTimeOffset At, string Action, string ActionLabel, string? Method, string? MethodLabel, string? By, string? Role, string Content);

// ---- Requests ----

/// <summary>One plan of the day of a request, to tell what the employee was to do that day.</summary>
public sealed record SheetRequestPlan(Guid PlanId, string Code, string Job, string? RaftCode);

public sealed record SheetRequestRow(
    Guid Id,
    Guid EmployeeId,
    string? EmployeeCode,
    string EmployeeName,
    string? PhoneNumber,
    EmployeeRequestType Type,
    DateOnly From,
    DateOnly To,
    TimeOnly? RequestedTime,
    string Reason,
    int StatusId,
    string Status,
    DateTimeOffset SentAt,
    DateTimeOffset? ReviewedAt,
    string? ReviewNote,
    string RowVersion,
    IReadOnlyList<SheetRequestPlan> Plans)
{
    /// <summary>The refused scan of an attendance code the request answers ("Nghi vấn"); null for a request not sent from a scan.</summary>
    public SheetRequestScan? Scan { get; init; }
}

/// <summary>The refused scan behind a request: the plan, when, how far, why (code and text), where the session got its position (<c>Zalo</c> or <c>Browser</c>) and the device.</summary>
public sealed record SheetRequestScan(
    Guid ScanAttemptId, Guid PlanId, string PlanCode, DateTimeOffset At, int? DistanceMeters, string ReasonCode, string Reason, string? LocationSource, string? DeviceLabel);

public sealed record ReviewItem(Guid? Id, string? RowVersion);

/// <param name="Items">One to 100 requests Awaiting review.</param>
/// <param name="Approved">True approves; false rejects (the note is then required).</param>
public sealed record ReviewRequestsRequest(IReadOnlyList<ReviewItem>? Items, bool? Approved, string? Response);

public sealed record ReviewOutcome(Guid Id, bool Ok, string Message, string? MessageCode);
