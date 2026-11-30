using System.Globalization;
using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Exceptions;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Farming;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Labor;

/// <summary>One row of the hours to công table as it is sent: from the minutes (inclusive) to below <paramref name="ToMinutes"/>, which is empty on the last row.</summary>
public sealed record AttendanceTierInput(int? FromMinutes, int? ToMinutes, decimal? Shifts);

/// <param name="BreakStart"><c>HH:mm</c>; both times, or neither for no break. The break of a work-day plan that has no work shift.</param>
/// <param name="BreakEnd"><c>HH:mm</c>, after the start.</param>
/// <param name="EffectiveFrom">After the last day of every pay period whose payroll is Finalized.</param>
/// <param name="RowVersion">The version the screen was read from.</param>
/// <param name="HoursCounted">Actual hours or the hours inside the work shift. Left out keeps the value in force on <paramref name="EffectiveFrom"/> (Actual before any version).</param>
/// <param name="Tiers">The hours to công table, in order, each row starting where the one before ends, the last one open ended, công in steps of 0.5 and growing. Left out keeps the table in force.</param>
public sealed record SaveAttendanceSettingsRequest(
    string? BreakStart, string? BreakEnd, AttendanceRoundingUnit? RoundingUnit, DateOnly? EffectiveFrom, string? RowVersion,
    HoursCountedMode? HoursCounted = null, IReadOnlyList<AttendanceTierInput>? Tiers = null);

public sealed record AttendanceTierView(int FromMinutes, int? ToMinutes, decimal Shifts);

/// <param name="EffectiveFrom">Null only for the settings when OMTS is set up: no break, no rounding, actual hours and the default table.</param>
/// <param name="Tiers">The hours to công table.</param>
public sealed record AttendanceSettingsView(
    TimeOnly? BreakStart, TimeOnly? BreakEnd, AttendanceRoundingUnit RoundingUnit, DateOnly? EffectiveFrom, HoursCountedMode HoursCounted, IReadOnlyList<AttendanceTierView> Tiers);

/// <param name="Current">The settings in force today.</param>
/// <param name="Versions">Every saved version, the latest date first, also one still to come.</param>
public sealed record AttendanceSettingsOverview(AttendanceSettingsView Current, IReadOnlyList<AttendanceSettingsView> Versions, string RowVersion);

/// <param name="Message">MSG-GEN-05.</param>
/// <param name="MessageCode">The code of <paramref name="Message"/>.</param>
public sealed record AttendanceSettingsSaved(AttendanceSettingsOverview Settings, string Message, string MessageCode);

/// <summary>
/// LABOR-15: the Cooperative Owner sets the break, the rounding unit, which hours are counted and the table of hours to công from a date; the earlier settings stay. The history has
/// no one row to version, so the settings go by the row of the cooperative they belong to (§I.3.2): each save moves it, and
/// parallel saves answer MSG06. The client asks MSG-LABOR-35 before it sends.
/// </summary>
public sealed class AttendanceSettingsService(
    IAttendanceSettingsRepository versions,
    ICooperativeRepository cooperatives,
    PayPeriodLock payPeriods,
    RowVersionGuard rowVersions,
    ICurrentUser currentUser,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    private static readonly string[] TimeFormats = ["HH:mm", "HH:mm:ss"];

    private static readonly AttendanceSettingsView SetUp = new(null, null, AttendanceRoundingUnit.None, null, HoursCountedMode.Actual, TiersOf(AttendanceTierRules.Default));

    public async Task<Result<AttendanceSettingsOverview>> GetAsync(CancellationToken cancellationToken) =>
        await cooperatives.GetCurrentAsync(cancellationToken) is { } cooperative
            ? Overview(await versions.ListAsync(cancellationToken), cooperative)
            : AppError.NotFound;

    public async Task<Result<AttendanceSettingsSaved>> SaveAsync(SaveAttendanceSettingsRequest request, CancellationToken cancellationToken)
    {
        // The history before the cooperative: a save that lands between them shows as a stale version, MSG06. The other way round
        // the version check passes first, and this save would then find that save's row, "change nothing" and hand back the old version.
        var all = await versions.ListAsync(cancellationToken);
        if (await cooperatives.GetCurrentAsync(cancellationToken) is not { } cooperative)
        {
            return AppError.NotFound;
        }

        var check = new FieldCheck();
        var breakStart = Time(check, request.BreakStart, "Break start");
        var breakEnd = Time(check, request.BreakEnd, "Break end");
        if (check.IsValid)
        {
            check.Check(breakStart is not null || breakEnd is null, "Break start");
            check.Check(breakStart is null || breakEnd > breakStart, "Break end");
        }

        check.Check(request.RoundingUnit is { } unit && Enum.IsDefined(unit), "Rounding unit");
        check.Check(request.HoursCounted is null || Enum.IsDefined(request.HoursCounted.Value), "Hours counted");
        var from = JobTypeFields.EffectiveDate(check, request.EffectiveFrom);
        var inForce = request.EffectiveFrom is { } day ? AttendanceSettingsVersion.EffectiveOn(all, day) : null;
        var hoursCounted = request.HoursCounted ?? inForce?.HoursCounted ?? HoursCountedMode.Actual;
        var tiers = TiersFrom(check, request.Tiers) ?? TiersOf(inForce is { Tiers.Count: > 0 } ? inForce.Tiers : AttendanceTierRules.Default);
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        if (await rowVersions.CheckAsync(cooperative, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        if (await payPeriods.CheckAsync(from, cancellationToken) is { } locked)
        {
            return locked;
        }

        var sameDate = all.FirstOrDefault(v => v.EffectiveFrom == from);
        if (sameDate is not null && sameDate.BreakStart == breakStart && sameDate.BreakEnd == breakEnd && sameDate.RoundingUnit == request.RoundingUnit
            && sameDate.HoursCounted == hoursCounted && TiersOf(sameDate.Tiers).SequenceEqual(tiers))
        {
            return Saved(all, cooperative);
        }

        var before = sameDate is null ? null : Snapshot(sameDate);
        var version = sameDate ?? new AttendanceSettingsVersion { EffectiveFrom = from };
        version.BreakStart = breakStart;
        version.BreakEnd = breakEnd;
        version.RoundingUnit = request.RoundingUnit!.Value;
        version.HoursCounted = hoursCounted;
        version.EnteredByAccountId = currentUser.AccountId ?? throw new InvalidOperationException("Attendance settings are saved by a logged-in Owner.");
        // The rows of a saved version are replaced one by one (a row added to a tracked parent by its collection would be read as already saved); a new version brings its rows with it.
        foreach (var old in version.Tiers.ToList())
        {
            versions.Remove(old);
        }

        foreach (var row in tiers)
        {
            var tier = new AttendanceTier { FromMinutes = row.FromMinutes, ToMinutes = row.ToMinutes, Shifts = row.Shifts };
            if (sameDate is null)
            {
                version.Tiers.Add(tier);
            }
            else
            {
                tier.VersionId = version.Id;
                versions.Add(tier);
            }
        }

        if (sameDate is null)
        {
            versions.Add(version);
        }
        else
        {
            unitOfWork.MarkChanged(version);
        }

        audit.Record(new AuditEntry("AttendanceSettings.Changed", nameof(AttendanceSettingsVersion)) { RecordId = version.Id, Before = before, After = Snapshot(version) });
        unitOfWork.MarkChanged(cooperative);
        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DuplicateRecordException)
        {
            // A parallel save of one date: the insert meets its index before the version check, which would answer the same.
            return AppError.Conflict(UserMessages.ConcurrentUpdateByAnotherUser);
        }

        return Saved(await versions.ListAsync(cancellationToken), cooperative);
    }

    private AttendanceSettingsSaved Saved(IReadOnlyList<AttendanceSettingsVersion> all, Cooperative cooperative)
    {
        var saved = UserMessages.Saved("Attendance settings");
        return new AttendanceSettingsSaved(Overview(all, cooperative), saved.Text, saved.Code);
    }

    private AttendanceSettingsOverview Overview(IReadOnlyList<AttendanceSettingsVersion> all, Cooperative cooperative)
    {
        var current = AttendanceSettingsVersion.EffectiveOn(all, timeProvider.Today());
        return new AttendanceSettingsOverview(current is null ? SetUp : View(current), all.Select(View).ToList(), RowVersionGuard.Encode(cooperative.RowVersion));
    }

    /// <summary>Blank is no time; the view's own <c>HH:mm:ss</c> may be sent back as it is.</summary>
    private static TimeOnly? Time(FieldCheck check, string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var readable = TimeOnly.TryParseExact(value.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
        check.Check(readable, field);
        return readable ? time : null;
    }

    /// <summary>The rows sent, checked (<see cref="AttendanceTierRules.Invalid"/>); null when none were sent or a row is wrong (the field goes on the check).</summary>
    private static List<AttendanceTierView>? TiersFrom(FieldCheck check, IReadOnlyList<AttendanceTierInput>? input)
    {
        if (input is null)
        {
            return null;
        }

        if (input.Any(t => t.FromMinutes is null || t.Shifts is null))
        {
            check.Check(false, "Tiers");
            return null;
        }

        var rows = input.Select(t => (From: t.FromMinutes!.Value, To: t.ToMinutes, Shifts: t.Shifts!.Value)).ToList();
        if (AttendanceTierRules.Invalid(rows) is { } field)
        {
            check.Check(false, field);
            return null;
        }

        return rows.Select(r => new AttendanceTierView(r.From, r.To, r.Shifts)).ToList();
    }

    private static List<AttendanceTierView> TiersOf(IEnumerable<AttendanceTier> tiers) =>
        tiers.OrderBy(t => t.FromMinutes).Select(t => new AttendanceTierView(t.FromMinutes, t.ToMinutes, t.Shifts)).ToList();

    private static AttendanceSettingsView View(AttendanceSettingsVersion v) =>
        new(v.BreakStart, v.BreakEnd, v.RoundingUnit, v.EffectiveFrom, v.HoursCounted, TiersOf(v.Tiers.Count > 0 ? v.Tiers : AttendanceTierRules.Default));

    private static object Snapshot(AttendanceSettingsVersion v) => new { v.BreakStart, v.BreakEnd, v.RoundingUnit, v.EffectiveFrom, v.HoursCounted, Tiers = TiersOf(v.Tiers) };
}
