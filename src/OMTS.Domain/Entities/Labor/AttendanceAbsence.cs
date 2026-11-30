using OMTS.Domain.Common;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Enums;

namespace OMTS.Domain.Entities.Labor;

/// <summary>
/// An employee marked as not working on a day, on the attendance sheet: excused or not, for the whole day or for one work-day plan of the day, with the colleague who worked in their place
/// when there is one. It is a record for tracking only and has no effect on hours or pay. An approved leave request makes the same mark on its days without a row here.
/// </summary>
public class AttendanceAbsence : AuditableEntity
{
    public Guid EmployeeId { get; set; }
    public Employee Employee { get; set; } = null!;

    /// <summary>Business date (UTC+7).</summary>
    public DateOnly Date { get; set; }

    /// <summary>The work-day plan the absence is about; null for the whole day.</summary>
    public Guid? WorkDayPlanId { get; set; }
    public WorkDayPlan? WorkDayPlan { get; set; }

    public AbsenceKind Kind { get; set; }

    public string? Reason { get; set; }

    /// <summary>The person who worked in place of the employee, chosen from the people of the plan.</summary>
    public Guid? SubstituteEmployeeId { get; set; }
    public Employee? Substitute { get; set; }
}
