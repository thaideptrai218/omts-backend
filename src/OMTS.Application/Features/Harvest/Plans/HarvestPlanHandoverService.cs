using OMTS.Application.Common.Results;
using OMTS.Application.Features.WorkDayPlans;

namespace OMTS.Application.Features.Harvest.Plans;

/// <summary>
/// The old buttons "Nhận" (receive), "Bàn giao" (hand over) and the Owner's manual "Hoàn thành" are gone: a confirmed plan (Đã chốt) records its lots from the lines, moves to Đang thu with the first lot or lane left out and
/// completes by itself when every line is done. The routes still answer, so a screen that has not dropped them learns why: 409 MSG-GEN-09 with the reason code <c>HARVEST_PLAN_AUTOMATIC</c> and nothing changed.
/// </summary>
public sealed class HarvestPlanHandoverService
{
    /// <summary>The reason code of a step that no longer exists.</summary>
    public const string AutomaticReason = "HARVEST_PLAN_AUTOMATIC";

    /// <summary>"Nhận" no longer exists.</summary>
    public Task<Result<HarvestPlanSaved>> ReceiveAsync(Guid planId, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<HarvestPlanSaved>>(Gone("Nhận"));

    /// <summary>"Bàn giao" no longer exists.</summary>
    public Task<Result<HarvestPlanSaved>> HandOverAsync(Guid planId, HarvestPlanActionRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Result<HarvestPlanSaved>>(Gone("Bàn giao"));

    /// <summary>The manual "Hoàn thành" no longer exists.</summary>
    public static AppError Finish() => Gone("Hoàn thành");

    private static AppError Gone(string step) => WorkDayPlanStaffingService.Refused(
        $"Kế hoạch thu hoạch không còn bước \"{step}\". Sau khi chốt kế hoạch, hãy ghi nhận lô thu hoạch từ từng dòng: kế hoạch tự chuyển sang Đang thu và tự hoàn thành khi mọi dòng đã có lô hoặc đã không thu.", AutomaticReason);
}
