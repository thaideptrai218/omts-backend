using System.Globalization;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Common.Validation;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Farming;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Features.Labor;

/// <param name="Start"><c>HH:mm</c>.</param>
/// <param name="End"><c>HH:mm</c>; at or before the start means the shift ends the next day.</param>
/// <param name="BreakMinutes">Minutes inside the shift that are not worked, 0 up to the length of the shift (at most 480); left out is 0.</param>
/// <param name="CheckInFrom"><c>HH:mm</c>: the time of day check-in is accepted from.</param>
/// <param name="CheckInTo"><c>HH:mm</c>: and until; before <paramref name="CheckInFrom"/> means after midnight.</param>
/// <param name="ZoneIds">The zones the shift applies to; empty or left out means every zone.</param>
/// <param name="IsActive">Left out keeps the value (a new shift is active).</param>
/// <param name="RowVersion">The version of the shift the screen was read from; not sent on create.</param>
public sealed record SaveWorkShiftRequest(
    string? Name, string? Start, string? End, int? BreakMinutes, string? CheckInFrom, string? CheckInTo, IReadOnlyList<Guid>? ZoneIds, bool? IsActive, string? RowVersion = null);

public sealed record WorkShiftZoneView(Guid Id, string Code, string Name);

/// <param name="EndsNextDay">The shift runs past midnight.</param>
/// <param name="DurationMinutes">From the start to the end, break included.</param>
/// <param name="InUse">A work-day plan names the shift, so it can be made inactive but not deleted.</param>
public sealed record WorkShiftView(
    Guid Id, string Name, TimeOnly Start, TimeOnly End, bool EndsNextDay, int DurationMinutes, int BreakMinutes, TimeOnly CheckInFrom, TimeOnly CheckInTo,
    IReadOnlyList<WorkShiftZoneView> Zones, bool IsActive, bool InUse, string RowVersion);

/// <param name="Message">MSG-GEN-05.</param>
/// <param name="MessageCode">The code of <paramref name="Message"/>.</param>
public sealed record WorkShiftSaved(WorkShiftView WorkShift, string Message, string MessageCode);

/// <summary>
/// The named work shifts of the farm: the Cooperative Owner adds, changes, makes inactive and deletes them; anyone who makes work-day plans reads the list to choose from. A shift
/// can be deleted only while no work-day plan names it.
/// </summary>
public sealed class WorkShiftService(
    IWorkShiftRepository shifts,
    IFarmingZoneRepository zones,
    RowVersionGuard rowVersions,
    AuditLogService audit,
    IUnitOfWork unitOfWork)
{
    private static readonly string[] TimeFormats = ["HH:mm", "HH:mm:ss"];

    public async Task<IReadOnlyList<WorkShiftView>> ListAsync(CancellationToken cancellationToken)
    {
        var all = await shifts.ListAsync(cancellationToken);
        var zoneNames = await ZoneRefsAsync(all.SelectMany(s => s.Zones).Select(z => z.ZoneId).Distinct().ToList(), cancellationToken);
        var views = new List<WorkShiftView>(all.Count);
        foreach (var shift in all)
        {
            views.Add(View(shift, zoneNames, await shifts.IsUsedAsync(shift.Id, cancellationToken)));
        }

        return views;
    }

    public async Task<Result<WorkShiftSaved>> AddAsync(SaveWorkShiftRequest request, CancellationToken cancellationToken)
    {
        var read = await ReadAsync(request, null, cancellationToken);
        if (read.Error is not null)
        {
            return read.Error;
        }

        var shift = new WorkShift();
        Apply(shift, read.Value!, isNew: true);
        shifts.Add(shift);
        audit.Record(new AuditEntry("WorkShift.Created", nameof(WorkShift)) { RecordId = shift.Id, RecordCode = shift.Name, After = Snapshot(shift) });
        return await SaveAsync(shift, cancellationToken);
    }

    public async Task<Result<WorkShiftSaved>> ChangeAsync(Guid id, SaveWorkShiftRequest request, CancellationToken cancellationToken)
    {
        if (await shifts.GetForEditAsync(id, cancellationToken) is not { } shift)
        {
            return AppError.NotFound;
        }

        var read = await ReadAsync(request, id, cancellationToken);
        if (read.Error is not null)
        {
            return read.Error;
        }

        if (await rowVersions.CheckAsync(shift, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var before = Snapshot(shift);
        Apply(shift, read.Value!, isNew: false);
        var (changedBefore, changedAfter) = AuditDiff.Changed(before, Snapshot(shift));
        if (changedAfter is not null)
        {
            audit.Record(new AuditEntry("WorkShift.Updated", nameof(WorkShift)) { RecordId = shift.Id, RecordCode = shift.Name, Before = changedBefore, After = changedAfter });
        }

        unitOfWork.MarkChanged(shift);
        return await SaveAsync(shift, cancellationToken);
    }

    /// <summary>Only while no work-day plan names the shift (409 MSG-GEN-09, <c>reasonCode</c> SHIFT_IN_USE); make it inactive instead.</summary>
    public async Task<Result<bool>> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await shifts.GetForEditAsync(id, cancellationToken) is not { } shift)
        {
            return AppError.NotFound;
        }

        if (await shifts.IsUsedAsync(id, cancellationToken))
        {
            return AppError.Conflict(
                UserMessages.WorkPlanRefused($"Ca {shift.Name} đã được dùng trong kế hoạch ngày làm nên không xóa được. Hãy ngừng hoạt động ca này."),
                new Dictionary<string, object?> { ["reasonCode"] = "SHIFT_IN_USE" });
        }

        foreach (var zone in shift.Zones.ToList())
        {
            shifts.Remove(zone);
        }

        shifts.Remove(shift);
        audit.Record(new AuditEntry("WorkShift.Deleted", nameof(WorkShift)) { RecordId = shift.Id, RecordCode = shift.Name, Before = Snapshot(shift) });
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (ForeignKeyViolationException)
        {
            // A plan took the shift between the check and the delete.
            return AppError.Conflict(UserMessages.ConcurrentUpdateByAnotherUser);
        }

        return true;
    }

    private sealed record Read(string Name, TimeOnly Start, TimeOnly End, int BreakMinutes, TimeOnly CheckInFrom, TimeOnly CheckInTo, List<Guid> ZoneIds, bool? IsActive);

    private async Task<Result<Read>> ReadAsync(SaveWorkShiftRequest request, Guid? exceptId, CancellationToken cancellationToken)
    {
        var check = new FieldCheck();
        var name = check.Required(DisplayNames.Normalize(request.Name), "Name", WorkShift.MaxName);
        var start = Time(check, request.Start, "Start");
        var end = Time(check, request.End, "End");
        var checkInFrom = Time(check, request.CheckInFrom, "Check-in from");
        var checkInTo = Time(check, request.CheckInTo, "Check-in to");
        var breakMinutes = request.BreakMinutes ?? 0;
        if (start is { } s && end is { } e)
        {
            check.Check(s != e, "End");
            var length = (int)(e.ToTimeSpan() - s.ToTimeSpan()).TotalMinutes + (e <= s ? 1440 : 0);
            check.Check(breakMinutes >= 0 && breakMinutes <= WorkShift.MaxBreakMinutes && breakMinutes < length, "Break minutes");
        }
        else
        {
            check.Check(breakMinutes >= 0 && breakMinutes <= WorkShift.MaxBreakMinutes, "Break minutes");
        }

        var zoneIds = (request.ZoneIds ?? []).Distinct().ToList();
        if (zoneIds.Count > 0)
        {
            check.Check((await zones.GetByIdsAsync(zoneIds, cancellationToken)).Count == zoneIds.Count, "Zones");
        }

        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        if (await shifts.FindByNameAsync(name, exceptId, cancellationToken) is { } same)
        {
            return AppError.AlreadyExists("Work shift", same.Id, "Name");
        }

        return new Read(name, start!.Value, end!.Value, breakMinutes, checkInFrom!.Value, checkInTo!.Value, zoneIds, request.IsActive);
    }

    /// <summary>A zone row of a saved shift is added and removed through the repository (a row added to a tracked parent by its collection would be read as already saved).</summary>
    private void Apply(WorkShift shift, Read read, bool isNew)
    {
        shift.Name = read.Name;
        (shift.Start, shift.End, shift.BreakMinutes) = (read.Start, read.End, read.BreakMinutes);
        (shift.CheckInFrom, shift.CheckInTo) = (read.CheckInFrom, read.CheckInTo);
        shift.IsActive = read.IsActive ?? shift.IsActive;
        foreach (var gone in shift.Zones.Where(z => !read.ZoneIds.Contains(z.ZoneId)).ToList())
        {
            shifts.Remove(gone);
        }

        foreach (var zoneId in read.ZoneIds.Where(id => shift.Zones.All(z => z.ZoneId != id)))
        {
            var row = new WorkShiftZone { ZoneId = zoneId };
            if (isNew)
            {
                shift.Zones.Add(row);
            }
            else
            {
                row.WorkShiftId = shift.Id;
                shifts.Add(row);
            }
        }
    }

    private async Task<Result<WorkShiftSaved>> SaveAsync(WorkShift shift, CancellationToken cancellationToken)
    {
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            return await shifts.FindByNameAsync(shift.Name, shift.Id, cancellationToken) is { } other
                ? AppError.AlreadyExists("Work shift", other.Id, "Name")
                : AppError.Conflict(UserMessages.ConcurrentUpdateByAnotherUser);
        }

        var saved = UserMessages.Saved("Work shift");
        var fresh = await shifts.GetForEditAsync(shift.Id, cancellationToken) ?? shift;
        var zoneNames = await ZoneRefsAsync(fresh.Zones.Select(z => z.ZoneId).ToList(), cancellationToken);
        return new WorkShiftSaved(View(fresh, zoneNames, await shifts.IsUsedAsync(fresh.Id, cancellationToken)), saved.Text, saved.Code);
    }

    private async Task<IReadOnlyDictionary<Guid, WorkShiftZoneView>> ZoneRefsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken) =>
        ids.Count == 0
            ? new Dictionary<Guid, WorkShiftZoneView>()
            : (await zones.GetByIdsAsync(ids, cancellationToken)).ToDictionary(z => z.Id, z => new WorkShiftZoneView(z.Id, z.Code, z.Name));

    private static WorkShiftView View(WorkShift shift, IReadOnlyDictionary<Guid, WorkShiftZoneView> zoneNames, bool inUse) => new(
        shift.Id, shift.Name, shift.Start, shift.End, shift.EndsNextDay, shift.DurationMinutes, shift.BreakMinutes, shift.CheckInFrom, shift.CheckInTo,
        shift.Zones.Select(z => zoneNames.GetValueOrDefault(z.ZoneId)).OfType<WorkShiftZoneView>().OrderBy(z => z.Code, StringComparer.CurrentCultureIgnoreCase).ToList(),
        shift.IsActive, inUse, RowVersionGuard.Encode(shift.RowVersion));

    private static TimeOnly? Time(FieldCheck check, string? value, string field)
    {
        var readable = TimeOnly.TryParseExact(value?.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
        check.Check(readable, field);
        return readable ? time : null;
    }

    private static object Snapshot(WorkShift s) => new
    {
        s.Name, s.Start, s.End, s.BreakMinutes, s.CheckInFrom, s.CheckInTo, s.IsActive, Zones = s.Zones.Select(z => z.ZoneId).Order().ToList(),
    };
}
