using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Domain.Entities.Identity;

namespace OMTS.Application.Features.Labor.AttendanceSheet;

/// <summary>
/// Who may read or change the attendance of an employee on the sheet: the Cooperative Owner always; otherwise the caller needs the ATTENDANCE permission in every zone of the card (the zone of its plan or of the
/// job periods of the day), or, when the card has none, in a working zone of the employee, or, for an employee with no working zone (a seasonal worker), in some zone.
/// </summary>
public sealed class SheetAccess(ZoneAccessGuard zones)
{
    public async Task<bool> MayAsync(Employee employee, IEnumerable<Guid> cardZoneIds, PermissionAction action, CancellationToken cancellationToken)
    {
        if (await zones.IsCooperativeOwnerAsync(cancellationToken))
        {
            return true;
        }

        var cardZones = cardZoneIds.Distinct().ToList();
        if (cardZones.Count > 0)
        {
            foreach (var zoneId in cardZones)
            {
                if (!await zones.AllowsAsync(PermissionFunctions.Attendance, action, zoneId, cancellationToken))
                {
                    return false;
                }
            }

            return true;
        }

        foreach (var working in employee.WorkingZones.Select(w => w.ZoneId))
        {
            if (await zones.AllowsAsync(PermissionFunctions.Attendance, action, working, cancellationToken))
            {
                return true;
            }
        }

        return employee.WorkingZones.Count == 0 && !(await zones.PermittedZonesAsync(PermissionFunctions.Attendance, action, cancellationToken)).IsEmpty;
    }
}
