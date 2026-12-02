using System.Text.Json;
using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Features.Labor.AttendanceSheet;

/// <summary>
/// What the attendance sheet reads: the employees of the caller's zones with their cards over a period (<see cref="AttendanceSheetBuilder"/>), the people of a plan to choose a substitute from, and the history of one
/// employee's day. The caller needs ATTENDANCE View; the employees follow the zones granted, narrowed by the zones the screen asked for.
/// </summary>
public sealed class AttendanceSheetQueryService(
    IWorkEmployeeReader employeeReader,
    IAttendanceSheetRepository sheet,
    IAttendanceRepository attendances,
    IAttendanceSettingsRepository settings,
    IAttendanceSessionRepository scans,
    IAccountRepository accounts,
    IAuditEventQuery auditEvents,
    SheetAccess access,
    ZoneAccessGuard zones,
    TimeProvider timeProvider)
{
    /// <summary>The longest period one call reads (a month and a bit).</summary>
    public const int MaxDays = 62;

    public async Task<Result<AttendanceSheetView>> SheetAsync(
        DateOnly? from, DateOnly? to, IReadOnlyCollection<Guid>? zoneIds, string? search, bool suspiciousOnly, CancellationToken cancellationToken)
    {
        if (from is null || to is null || to < from || to.Value.DayNumber - from.Value.DayNumber >= MaxDays)
        {
            return AppError.InvalidFields([from is null ? "From" : "To"]);
        }

        var chosen = PermittedZones.Choose(null, zoneIds);
        if (!chosen.IsSuccess)
        {
            return chosen.Error!;
        }

        var shown = (await zones.PermittedZonesAsync(PermissionFunctions.Attendance, PermissionAction.View, cancellationToken)).Narrow(chosen.Value);
        if (shown.IsEmpty)
        {
            return new AttendanceSheetView(from.Value, to.Value, [], 0);
        }

        var zoneList = shown.ZoneIds?.ToList();
        var people = await employeeReader.ListEmployedAsync(zoneList, from.Value, cancellationToken);
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            people = people.Where(e => Contains(e.FullName, term) || Contains(e.Code, term) || Contains(e.PhoneNumber, term)).ToList();
        }

        var ids = people.Select(e => e.Id).ToList();
        var data = new SheetData(
            people,
            await sheet.ListAttendancesAsync(ids, from.Value, to.Value, cancellationToken),
            await sheet.ListAssignmentsAsync(ids, from.Value, to.Value, cancellationToken),
            await sheet.ListConfirmedMembersAsync(ids, from.Value, to.Value, cancellationToken),
            await sheet.ListAbsencesAsync(ids, from.Value, to.Value, cancellationToken),
            await sheet.ListApprovedLeaveAsync(ids, from.Value, to.Value, cancellationToken),
            await settings.ListAsync(cancellationToken),
            await AttendanceEvidenceIndex.LoadAsync(scans, accounts, ids, from.Value, to.Value, cancellationToken));
        var employees = AttendanceSheetBuilder.Build(data, from.Value, to.Value, timeProvider.GetUtcNow());
        if (suspiciousOnly)
        {
            employees = employees.Where(e => e.Days.Any(d => d.Cards.Any(c => c.Suspicious))).ToList();
        }

        var awaiting = await sheet.CountAwaitingRequestsAsync(zoneList, cancellationToken);
        return new AttendanceSheetView(from.Value, to.Value, employees, awaiting);
    }

    private static bool Contains(string? text, string term) => text is not null && text.Contains(term, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>The people of a plan, for the choice of who worked in place of an absent member (the person asking is left to the screen to leave out).</summary>
    public async Task<Result<IReadOnlyList<SheetPerson>>> PlanPeopleAsync(Guid planId, CancellationToken cancellationToken)
    {
        var plan = await sheet.GetPlanAsync(planId, cancellationToken);
        if (plan is null)
        {
            return AppError.NotFound;
        }

        if (!await zones.IsCooperativeOwnerAsync(cancellationToken) && !await zones.AllowsAsync(PermissionFunctions.Attendance, PermissionAction.View, plan.ZoneId, cancellationToken))
        {
            return AppError.Forbidden;
        }

        var members = await sheet.ListPlanMembersAsync(planId, cancellationToken);
        return Result<IReadOnlyList<SheetPerson>>.Success(members.Select(m => new SheetPerson(m.EmployeeId, m.Employee.Code, m.Employee.FullName, m.State.ToString())).ToList());
    }

    /// <summary>The history of the attendance of one employee on one day, oldest first: what was recorded, by what means and by whom, with the changes the sheet made.</summary>
    public async Task<Result<IReadOnlyList<SheetHistoryEntry>>> HistoryAsync(Guid? employeeId, DateOnly? day, CancellationToken cancellationToken)
    {
        if (employeeId is not { } id || id == Guid.Empty || day is not { } date || date == default)
        {
            return AppError.InvalidFields([employeeId is null ? "Employee" : "Date"]);
        }

        var employee = (await employeeReader.GetForWorkAsync([id], cancellationToken)).FirstOrDefault();
        if (employee is null)
        {
            return AppError.NotFound;
        }

        var periods = (await sheet.ListAssignmentsAsync([id], date, date, cancellationToken)).Select(p => p.ZoneId);
        if (!await access.MayAsync(employee, periods, PermissionAction.View, cancellationToken))
        {
            return AppError.Forbidden;
        }

        var rows = new List<AuditHistoryRow>();
        if (await attendances.GetAsync(id, date, cancellationToken) is { } record)
        {
            rows.AddRange(await auditEvents.HistoryOfRecordAsync(nameof(Attendance), record.Id, cancellationToken));
        }

        foreach (var row in await auditEvents.HistoryOfRecordAsync(AttendanceSheetCommandService.RecordType, id, cancellationToken))
        {
            if (DateOf(row) == date)
            {
                rows.Add(row);
            }
        }

        return Result<IReadOnlyList<SheetHistoryEntry>>.Success(rows.OrderBy(r => r.Values.Event.OccurredAt).ThenBy(r => r.Values.Event.Id).Select(Entry).ToList());
    }

    private static DateOnly? DateOf(AuditHistoryRow row)
    {
        foreach (var json in new[] { row.Values.After, row.Values.Before })
        {
            if (AuditValueSerializer.ForDisplay(json) is { ValueKind: JsonValueKind.Object } values && values.TryGetProperty("Date", out var date) && DateOnly.TryParse(date.GetString(), out var parsed))
            {
                return parsed;
            }
        }

        return null;
    }

    private static SheetHistoryEntry Entry(AuditHistoryRow row)
    {
        var e = row.Values.Event;
        var after = AuditValueSerializer.ForDisplay(row.Values.After);
        var before = AuditValueSerializer.ForDisplay(row.Values.Before);
        var (label, method) = e.Action switch
        {
            "Attendance.CheckedIn" => ("Chấm công vào", MethodOf(after, "CheckInMethod")),
            "Attendance.CheckedOut" => ("Chấm công ra", MethodOf(after, "CheckOutMethod")),
            "Attendance.Corrected" => ("Sửa chấm công", "Correction"),
            "Attendance.AppliedFromRequest" => ("Duyệt yêu cầu của nhân viên", "Request"),
            "Attendance.Reopened" => ("Mở lại chấm công", "Manual"),
            AttendanceSheetCommandService.MarkedAction => ("Chấm công thủ công", MethodOf(after, "Method")),
            AttendanceSheetCommandService.AbsentAction => ("Đánh dấu nghỉ", null),
            AttendanceSheetCommandService.ClearedAction => ("Hủy chấm công", null),
            AttendanceSheetCommandService.MovedAction => ("Chuyển sang KNL khác", "Manual"),
            _ => (e.Action, null),
        };
        var name = e.ActorEmployeeId is not null ? e.ActorEmployeeName : e.ActorAccountName;
        return new SheetHistoryEntry(
            e.Id, e.OccurredAt, e.Action, label, method, MethodLabel(method), name ?? "Hệ thống", RecordHistoryLabels.RoleLabel(row.ActorRole), Content(e.Action, before, after, e.Reason));
    }

    private static string? MethodOf(JsonElement? values, string field) =>
        values is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The ways a time is recorded, as a reader names them: the QR codes, by hand, and the request of the employee in the Mini App.</summary>
    internal static string? MethodLabel(string? method) => method switch
    {
        "QrCode" or "PlanCode" => "QR",
        "Manual" or "Correction" or "CrewStart" => "Thủ công",
        "Request" => "Yêu cầu Mini App",
        _ => null,
    };

    private static string Content(string action, JsonElement? before, JsonElement? after, string? reason)
    {
        var parts = new List<string>();
        var plan = Text(after, "PlanCode") ?? Text(before, "PlanCode");
        if (plan is not null)
        {
            parts.Add($"KNL {plan}");
        }

        switch (action)
        {
            case AttendanceSheetCommandService.AbsentAction:
                parts.Add(Text(after, "Kind") == "Excused" ? "Nghỉ có phép" : "Nghỉ không phép");
                break;
            case AttendanceSheetCommandService.ClearedAction:
                parts.Add("Đã hủy chấm công");
                break;
            case AttendanceSheetCommandService.MovedAction:
                parts.Add($"Làm tiếp từ {Clock(after, "At") ?? "—"}");
                break;
            default:
                var checkIn = Clock(after, "CheckInAt");
                var checkOut = Clock(after, "CheckOutAt");
                if (checkIn is not null)
                {
                    parts.Add($"Vào {checkIn}");
                }

                if (checkOut is not null)
                {
                    parts.Add($"Ra {checkOut}");
                }

                break;
        }

        if (!string.IsNullOrWhiteSpace(reason))
        {
            parts.Add($"Lý do: {reason}");
        }

        return string.Join(" · ", parts);
    }

    private static string? Text(JsonElement? values, string field) =>
        values is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>A time stored in a snapshot as the time of the business day (UTC+7), <c>HH:mm</c>.</summary>
    private static string? Clock(JsonElement? values, string field) =>
        Text(values, field) is { } text && DateTimeOffset.TryParse(text, out var at) ? at.ToOffset(BusinessClock.UtcOffset).ToString("HH:mm") : null;
}
