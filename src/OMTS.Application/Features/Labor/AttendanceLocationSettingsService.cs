using OMTS.Application.Common;
using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Farming;
using OMTS.Domain.Entities.Identity;

namespace OMTS.Application.Features.Labor;

/// <summary>The location rules of the attendance sessions: the radius in metres, the metres allowed beyond it when the position of the session has no accuracy (Zalo), the minutes a session lasts, and whether a position is required.</summary>
/// <param name="RowVersion">The version of the cooperative record the settings live on.</param>
public sealed record AttendanceLocationSettingsView(int RadiusMeters, int GpsAllowanceMeters, int SessionMinutes, bool RequireLocation, string RowVersion);

public sealed record UpdateAttendanceLocationSettingsRequest(int? RadiusMeters, int? GpsAllowanceMeters, int? SessionMinutes, bool? RequireLocation, string? RowVersion);

/// <param name="Message">MSG-GEN-05.</param>
/// <param name="MessageCode">The code of <paramref name="Message"/>.</param>
public sealed record AttendanceLocationSettingsSaved(AttendanceLocationSettingsView Settings, string Message, string MessageCode);

/// <summary>
/// The Owner sets how attendance sessions check the position (owner decisions of 01/12/2026): 150 m by default (the accuracy of the position, at most 100 m, is added; a Zalo position has none, so the GPS allowance of 50 m by default, at most 100, is added instead), 15 minutes by default (under 240), a position
/// required by default. A session keeps the radius and the rule it opened with, so a change applies to the sessions opened after it. The settings live on the cooperative row, like the harvest settings, so
/// saving them also makes an open profile form stale, and the other way round.
/// </summary>
public sealed class AttendanceLocationSettingsService(ICooperativeRepository cooperatives, RowVersionGuard rowVersions, AuditLogService audit, IUnitOfWork unitOfWork)
{
    public const string RadiusField = "Radius";
    public const string GpsAllowanceField = "GPS allowance";
    public const string SessionMinutesField = "Session minutes";
    public const string RequireLocationField = "Require location";

    public const int MinRadiusMeters = 10;
    public const int MaxRadiusMeters = 5000;
    public const int MinSessionMinutes = 1;
    public const int MaxGpsAllowanceMeters = 100;

    /// <summary>A session runs at most 4 hours from its opening, extensions included, so the minutes of one session or extension stay below that.</summary>
    public const int MaxSessionMinutes = 239;

    public async Task<Result<AttendanceLocationSettingsView>> GetAsync(CancellationToken cancellationToken) =>
        await cooperatives.GetCurrentAsync(cancellationToken) is { } cooperative ? View(cooperative) : AppError.NotFound;

    public async Task<Result<AttendanceLocationSettingsSaved>> UpdateAsync(UpdateAttendanceLocationSettingsRequest request, CancellationToken cancellationToken)
    {
        var cooperative = await cooperatives.GetCurrentAsync(cancellationToken);
        if (cooperative is null)
        {
            return AppError.NotFound;
        }

        var check = new FieldCheck();
        check.Check(request.RadiusMeters is >= MinRadiusMeters and <= MaxRadiusMeters, RadiusField);
        check.Check(request.GpsAllowanceMeters is >= 0 and <= MaxGpsAllowanceMeters, GpsAllowanceField);
        check.Check(request.SessionMinutes is >= MinSessionMinutes and <= MaxSessionMinutes, SessionMinutesField);
        check.Check(request.RequireLocation is not null, RequireLocationField);
        if (!check.IsValid)
        {
            return AppError.InvalidFields(check.Invalid);
        }

        if (await rowVersions.CheckAsync(cooperative, request.RowVersion, cancellationToken) is { } conflict)
        {
            return conflict;
        }

        var before = Snapshot(cooperative);
        cooperative.AttendanceRadiusMeters = request.RadiusMeters!.Value;
        cooperative.AttendanceGpsAllowanceMeters = request.GpsAllowanceMeters!.Value;
        cooperative.AttendanceSessionMinutes = request.SessionMinutes!.Value;
        cooperative.AttendanceRequireLocation = request.RequireLocation!.Value;
        var (changedBefore, changedAfter) = AuditDiff.Changed(before, Snapshot(cooperative));
        if (changedAfter is not null)
        {
            audit.Record(new AuditEntry("Cooperative.AttendanceLocationSettingsChanged", nameof(Cooperative)) { RecordId = cooperative.Id, Before = changedBefore, After = changedAfter });
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        var saved = UserMessages.Saved("Attendance location settings");
        return new AttendanceLocationSettingsSaved(View(cooperative), saved.Text, saved.Code);
    }

    private static AttendanceLocationSettingsView View(Cooperative cooperative) =>
        new(cooperative.AttendanceRadiusMeters, cooperative.AttendanceGpsAllowanceMeters, cooperative.AttendanceSessionMinutes, cooperative.AttendanceRequireLocation, RowVersionGuard.Encode(cooperative.RowVersion));

    private static object Snapshot(Cooperative cooperative) =>
        new { cooperative.AttendanceRadiusMeters, cooperative.AttendanceGpsAllowanceMeters, cooperative.AttendanceSessionMinutes, cooperative.AttendanceRequireLocation };
}
