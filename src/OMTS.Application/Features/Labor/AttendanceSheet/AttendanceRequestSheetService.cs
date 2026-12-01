using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Labor.Work;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor.AttendanceSheet;

/// <summary>
/// The requests of employees as the review dialog of the attendance sheet shows them (leave, a missed check-in, a missed check-out), filtered by status, type, employee and the day they were sent, each with the
/// plans of its day for context; and the review of many at once. Approving is <see cref="EmployeeRequestService.ReviewAsync"/>: a missed time is written to the attendance of its day; an approved leave marks
/// its days Nghỉ có phép on the sheet. Each request is decided on its own, so one that cannot be approved does not stop the others.
/// </summary>
public sealed class AttendanceRequestSheetService(
    IAttendanceSheetRepository sheet,
    EmployeeRequestService requests,
    IStatusCatalog statusCatalog,
    ZoneAccessGuard zones,
    IUnitOfWork unitOfWork)
{
    private const int MaxRows = 500;
    private const int MaxReview = 100;

    public async Task<Result<IReadOnlyList<SheetRequestRow>>> ListAsync(
        int? statusId, IReadOnlyCollection<EmployeeRequestType>? types, string? search, DateOnly? sentFrom, DateOnly? sentTo, CancellationToken cancellationToken)
    {
        if (statusId is { } id && id is not (StatusIds.EmployeeRequest.AwaitingReview or StatusIds.EmployeeRequest.Approved or StatusIds.EmployeeRequest.Rejected))
        {
            return AppError.Invalid("Status");
        }

        if (types is not null && types.Any(t => !Enum.IsDefined(t)))
        {
            return AppError.Invalid("Type");
        }

        if (sentFrom is { } from && sentTo is { } to && to < from)
        {
            return AppError.Invalid("Date");
        }

        var permitted = await zones.PermittedZonesAsync(PermissionFunctions.Attendance, PermissionAction.View, cancellationToken);
        if (permitted.IsEmpty)
        {
            return Result<IReadOnlyList<SheetRequestRow>>.Success([]);
        }

        var filter = new AttendanceRequestFilter(statusId is { } one ? [one] : null, types, search, sentFrom, sentTo, permitted.AllZones ? null : permitted.ZoneIds.ToList());
        var rows = await sheet.ListRequestsAsync(filter, MaxRows, cancellationToken);
        var onePerDay = rows.Where(r => r.Type != EmployeeRequestType.Leave).ToList();
        var members = onePerDay.Count == 0
            ? []
            : await sheet.ListConfirmedMembersAsync(onePerDay.Select(r => r.EmployeeId).Distinct().ToList(), onePerDay.Min(r => r.FromDate), onePerDay.Max(r => r.FromDate), cancellationToken);
        var plansByDay = members.ToLookup(m => (m.EmployeeId, m.Plan.WorkDate));
        return Result<IReadOnlyList<SheetRequestRow>>.Success(rows.Select(r => new SheetRequestRow(
            r.Id, r.EmployeeId, r.Employee.Code, r.Employee.FullName, r.Employee.PhoneNumber, r.Type, r.FromDate, r.ToDate, r.RequestedTime, r.Reason, r.StatusId,
            statusCatalog.DisplayNameOf(r.StatusId), r.SentAt, r.ReviewedAt, r.ReviewNote, RowVersionGuard.Encode(r.RowVersion),
            r.Type == EmployeeRequestType.Leave
                ? []
                : plansByDay[(r.EmployeeId, r.FromDate)].OrderBy(m => m.Plan.Code, StringComparer.Ordinal)
                    .Select(m => new SheetRequestPlan(m.PlanId, m.Plan.Code, m.Plan.JobType?.Name ?? string.Empty, m.Plan.Raft?.Code)).ToList())
        {
            Scan = ScanOf(r),
        }).ToList());
    }

    /// <summary>The refused scan a request answers, with the distance and where the session got its position, so the reviewer sees what the employee was told.</summary>
    private static SheetRequestScan? ScanOf(EmployeeRequest request) => request.ScanAttempt is { } scan
        ? new SheetRequestScan(
            scan.Id, scan.WorkDayPlanId, scan.WorkDayPlan?.Code ?? string.Empty, scan.At, scan.DistanceMeters, scan.ReasonCode ?? string.Empty, AttendanceScanReasons.Label(scan.ReasonCode),
            scan.Session?.LocationSource?.ToString(), AttendanceLocationRules.DeviceLabel(scan.DeviceHash))
        : null;

    /// <summary>Approves or rejects each request on its own; the answer says for each whether it was decided and, if not, why.</summary>
    public async Task<Result<IReadOnlyList<ReviewOutcome>>> ReviewAsync(ReviewRequestsRequest request, CancellationToken cancellationToken)
    {
        var items = request.Items ?? [];
        if (items.Count is < 1 or > MaxReview || items.Any(i => i.Id is null || i.Id == Guid.Empty) || items.Select(i => i.Id).Distinct().Count() != items.Count)
        {
            return AppError.Invalid("Items");
        }

        if (request.Approved is null || (request.Approved == false && string.IsNullOrWhiteSpace(request.Response)))
        {
            return AppError.Invalid(request.Approved is null ? "Approved" : "Note");
        }

        var outcomes = new List<ReviewOutcome>(items.Count);
        foreach (var item in items)
        {
            var id = item.Id!.Value;
            var result = await requests.ReviewAsync(id, new ReviewEmployeeRequest(request.Approved, request.Response, item.RowVersion), cancellationToken);
            if (result.IsSuccess)
            {
                outcomes.Add(new ReviewOutcome(id, true, request.Approved == true ? "Đã duyệt." : "Đã từ chối.", null));
                continue;
            }

            // A refused request may have left changes on the tracked records; they must not be saved with the next one.
            unitOfWork.DiscardChanges();
            outcomes.Add(new ReviewOutcome(id, false, result.Error!.Message.Text, result.Error.Message.Code));
        }

        return Result<IReadOnlyList<ReviewOutcome>>.Success(outcomes);
    }
}
