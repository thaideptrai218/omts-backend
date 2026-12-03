using OMTS.Domain.Entities.Platform;

namespace OMTS.Infrastructure.Persistence.Seed;

internal static class PhotoTypeSeed
{
    public static readonly PhotoType[] Types =
    [
        new() { Id = PhotoTypeIds.Raft, Name = "Bè" },
        new() { Id = PhotoTypeIds.LaneIncident, Name = "Sự cố làn" },
        new() { Id = PhotoTypeIds.NurseryStart, Name = "Bắt đầu đợt ươm" },
        new() { Id = PhotoTypeIds.NurseryCompletion, Name = "Hoàn tất đợt ươm" },
        new() { Id = PhotoTypeIds.Seeding, Name = "Xuống giống" },
        new() { Id = PhotoTypeIds.CyclePlan, Name = "Kế hoạch vụ nuôi" },
        new() { Id = PhotoTypeIds.CultivationLog, Name = "Nhật ký canh tác" },
        new() { Id = PhotoTypeIds.HarvestLot, Name = "Lô thu hoạch" },
        new() { Id = PhotoTypeIds.QualityClaim, Name = "Khiếu nại chất lượng" },
        new() { Id = PhotoTypeIds.InputItem, Name = "Vật tư" },
        new() { Id = PhotoTypeIds.Product, Name = "Sản phẩm" },
        new() { Id = PhotoTypeIds.Landing, Name = "Trang giới thiệu" },
    ];
}
