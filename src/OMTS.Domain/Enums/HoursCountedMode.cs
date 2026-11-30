namespace OMTS.Domain.Enums;

/// <summary>Which hours of a day count towards the pay: the time actually worked, or only the part of it that falls inside the work shift of the plan.</summary>
public enum HoursCountedMode
{
    /// <summary>From the check-in to the check-out, whatever the shift.</summary>
    Actual = 0,

    /// <summary>Only the time between the start and the end of the shift of the work-day plan; a plan without a shift counts the actual time.</summary>
    InsideShift = 1,
}
