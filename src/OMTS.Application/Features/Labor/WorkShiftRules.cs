using OMTS.Application.Common;
using OMTS.Application.Common.Messages;
using OMTS.Application.Common.Results;
using OMTS.Domain.Entities.Labor;

namespace OMTS.Application.Features.Labor;

/// <summary>The rules of a work shift as pure functions on the entity, so they are unit tested and every endpoint gives one answer.</summary>
public static class WorkShiftRules
{
    /// <summary>The reason code of the refusal of a check-in outside the check-in window.</summary>
    public const string OutsideCheckInWindow = "OUTSIDE_CHECK_IN_WINDOW";

    /// <summary>When the shift starts on <paramref name="day"/>; null with no shift.</summary>
    public static DateTimeOffset? StartOf(WorkShift? shift, DateOnly day) =>
        shift is null ? null : BusinessClock.FromLocal(day.ToDateTime(shift.Start));

    /// <summary>When the shift ends for the day it starts on: the next day when it runs overnight; null with no shift.</summary>
    public static DateTimeOffset? EndOf(WorkShift? shift, DateOnly day) =>
        shift is null ? null : StartOf(shift, day)!.Value.AddMinutes(shift.DurationMinutes);

    /// <summary>
    /// 409 MSG-GEN-09 (<c>reasonCode</c> OUTSIDE_CHECK_IN_WINDOW) when <paramref name="now"/> is outside the check-in window of the shift of the plan; null when it is inside, or the plan has no shift.
    /// </summary>
    public static AppError? CheckInRefusal(WorkDayPlan plan, DateTimeOffset now)
    {
        if (plan.WorkShift is not { } shift)
        {
            return null;
        }

        var time = TimeOnly.FromDateTime(now.ToOffset(BusinessClock.UtcOffset).DateTime);
        if (shift.AllowsCheckInAt(time))
        {
            return null;
        }

        var text = $"Ca {shift.Name} chỉ cho chấm công vào từ {shift.CheckInFrom:HH\\:mm} đến {shift.CheckInTo:HH\\:mm}. Hiện chưa trong khoảng giờ này nên chưa thể chấm công vào.";
        return AppError.Conflict(
            UserMessages.WorkPlanRefused(text),
            new Dictionary<string, object?> { ["reasonCode"] = OutsideCheckInWindow, ["workDayPlanId"] = plan.Id, ["from"] = shift.CheckInFrom, ["to"] = shift.CheckInTo });
    }
}
