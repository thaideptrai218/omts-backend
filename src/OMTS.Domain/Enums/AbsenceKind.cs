namespace OMTS.Domain.Enums;

/// <summary>The kind of a day (or a work-day plan of a day) an employee did not work, marked on the attendance sheet. Tracking only: neither kind changes the pay.</summary>
public enum AbsenceKind
{
    /// <summary>Nghỉ có phép.</summary>
    Excused,

    /// <summary>Nghỉ không phép.</summary>
    Unexcused,
}
