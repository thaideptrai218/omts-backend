namespace OMTS.Application.Features.Notifications;

/// <summary>
/// What a ZNS message calls each notification type (the parameter <c>notification_type</c>, at most 30 characters): the title the Mini App shows for it, shortened where it is too long.
/// Every type traders or staff receive has one; a test names the missing ones.
/// </summary>
public static class NotificationZnsLabels
{
    public const int MaxLength = 30;

    private const string Other = "Thông báo mới";

    private static readonly Dictionary<string, string> ByType = new(StringComparer.Ordinal)
    {
        // Traders.
        [NotificationTypes.TraderAccessApproved] = "Tài khoản đã được duyệt",
        [NotificationTypes.PurchaseRequestResponse] = "HTX phản hồi yêu cầu mua",
        ["PURCHASE_REQUEST_RESPONDED"] = "HTX phản hồi yêu cầu mua",
        [NotificationTypes.PurchaseRequestProposal] = "HTX đề xuất điều chỉnh",
        [NotificationTypes.ProvenanceWithdrawn] = "Thu hồi thông tin nguồn gốc",
        [NotificationTypes.QualityClaimResponse] = "HTX trả lời khiếu nại",
        [NotificationTypes.QualityClaimCooperativeAnswer] = "HTX trả lời mức giảm giá",
        [NotificationTypes.HarvestWeighingSent] = "HTX gửi số cân",
        [NotificationTypes.HarvestWeighingClosed] = "HTX chốt phiếu cân",
        [NotificationTypes.HarvestWeighingReopened] = "HTX mở lại phiếu cân",

        // Staff.
        [NotificationTypes.WorkAssignment] = "Cập nhật phân công",
        [NotificationTypes.WorkDayPlanInvited] = "Mời làm việc",
        [NotificationTypes.WorkDayPlanUnsuccessful] = "Lời mời không thành công",
        [NotificationTypes.WorkDayPlanChanged] = "Lịch làm việc thay đổi",
        [NotificationTypes.WorkDayPlanOrder] = "Lệnh làm việc",
        [NotificationTypes.WorkDayPlanStaffing] = "Kế hoạch ngày làm",
        ["WORK_PLAN_STAFF_RESPONDED"] = "Kế hoạch ngày làm",
        ["PURCHASE_SHIFT_INVITED"] = "Mời xác nhận ca làm",
        ["PURCHASE_SHIFT_ASSIGNED"] = "Được phân ca làm",
        ["PURCHASE_SHIFT_CLOSED"] = "Ca làm đã đóng",
        ["PURCHASE_SHIFT_CONFIRMED"] = "HTX đã nhận đơn",
        ["EMPLOYEE_LEAVE_REVIEWED"] = "Phản hồi nghỉ phép",
        [NotificationTypes.WaterAlert] = "Cảnh báo chất lượng nước",
        [NotificationTypes.WaterAlertWithdrawn] = "Đã gỡ cảnh báo nước",
        [NotificationTypes.WaterMeasurementOverdue] = "Quá hạn đo nước",
        [NotificationTypes.HarvestPlanAssigned] = "Kế hoạch thu hoạch mới",
        [NotificationTypes.HarvestLotAutoCloseWarning] = "Lô hàu sắp tự đóng",
        [NotificationTypes.CycleCloseReminder] = "Nhắc đóng vụ nuôi",
        [NotificationTypes.PendingSaleStopped] = "Đơn bán bị dừng cuối ngày",
        [NotificationTypes.CustomerMoneyOwedBack] = "HTX cần trả lại tiền cho khách",
        [NotificationTypes.PurchaseReceiptCancelledPaidInAdvance] = "HTX trả trước nhà cung cấp",
    };

    public static string Of(string type) => ByType.GetValueOrDefault(type, Other);

    /// <summary>False when the type would only read <c>Thông báo mới</c>.</summary>
    public static bool Names(string type) => ByType.ContainsKey(type);
}
