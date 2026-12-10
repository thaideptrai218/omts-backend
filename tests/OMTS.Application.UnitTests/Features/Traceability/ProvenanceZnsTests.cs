using OMTS.Application.Features.Traceability.Origin;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Traceability;

/// <summary>The values of the ZNS origin template, read from a lot of the provenance page.</summary>
public class ProvenanceZnsTests
{
    private static readonly string Token = new('x', 22);
    private static readonly DateOnly Seeded = new(2025, 10, 2);
    private static readonly DateOnly Harvested = new(2026, 12, 5);

    [Fact]
    public void Every_parameter_of_the_template_is_filled_from_the_lot()
    {
        var seedings = new List<ProvenanceSeeding> { new(Seeded, "Hàu giống Ninh Bình", "NCC A"), new(Seeded.AddDays(9), "Hàu giống Ninh Bình", "NCC B") };

        var data = ProvenanceZns.DataOf("Ngô Minh Sơn", Lot(["Hàu Thái Bình Dương"], seedings, Water(false, true)), Token);

        Assert.Equal(
            new Dictionary<string, string>
            {
                ["customer_name"] = "Ngô Minh Sơn",
                ["lot_code"] = "LO000125",
                ["product_name"] = "Hàu Thái Bình Dương",
                ["zone_name"] = "Vùng nuôi Ngọc Vừng",
                ["raft_code"] = "BE012",
                ["seed_name"] = "Hàu giống Ninh Bình",
                ["harvest_date"] = "05/12/2026",
                ["farming_time"] = "14 tháng 3 ngày",
                ["water_status"] = "Đạt ngưỡng an toàn",
                ["qr_token"] = Token,
            },
            data);
    }

    // Zalo refuses the whole message for a missing value, or one longer than its parameter allows.
    [Fact]
    public void What_is_not_known_has_a_placeholder_and_what_is_too_long_is_cut()
    {
        var data = ProvenanceZns.DataOf(new string('A', 40), Lot([new string('B', 150), new string('C', 150)], [], null), Token);

        Assert.Equal(new string('A', 30), data["customer_name"]);
        Assert.Equal(200, data["product_name"].Length);
        Assert.Equal(("Đang cập nhật", "Đang cập nhật", "Chưa có số đo"), (data["seed_name"], data["farming_time"], data["water_status"]));
    }

    [Fact]
    public void The_water_status_is_that_of_the_last_measurement() =>
        Assert.Equal("Ngoài ngưỡng an toàn", ProvenanceZns.DataOf("A", Lot(["P"], [], Water(true, false)), Token)["water_status"]);

    [Theory]
    [InlineData("2026-12-05", "2026-12-05", "0 ngày")]
    [InlineData("2026-11-06", "2026-12-05", "29 ngày")]
    [InlineData("2026-11-05", "2026-12-05", "1 tháng")]
    [InlineData("2025-10-02", "2026-12-05", "14 tháng 3 ngày")]
    [InlineData("2026-01-31", "2026-02-28", "1 tháng")]
    [InlineData("2026-01-31", "2026-03-01", "1 tháng 1 ngày")]
    public void The_farming_time_is_in_months_and_days(string seeded, string harvested, string expected) =>
        Assert.Equal(expected, ProvenanceZns.FarmingTime(DateOnly.Parse(seeded), DateOnly.Parse(harvested)));

    private static List<ProvenanceWater> Water(params bool[] within) =>
        within.Select((w, i) => new ProvenanceWater(Harvested.AddDays(i - 10), 8m, 25m, 24m, w)).ToList();

    private static ProvenanceLot Lot(IReadOnlyList<string> products, IReadOnlyList<ProvenanceSeeding> seedings, IReadOnlyList<ProvenanceWater>? water) => new(
        "LO000125", products, HarvestLotOriginState.Published, null, null, null, null,
        new ProvenanceOrigin(
            Harvested, "BE012", "Vùng nuôi Ngọc Vừng", null, seedings, null, [], [],
            water is null ? null : new ProvenanceFarm(null, null, null, 0, 0, [], [], water, [])));
}
