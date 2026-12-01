using System.Net;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Harvest;
using OMTS.Api.IntegrationTests.Infrastructure;

namespace OMTS.Api.IntegrationTests.Traceability;

/// <summary>
/// The cages of a recorded lot are locked also when its harvest data is corrected from the trace screen of a closed cycle (owner decision of 30/11/2026): another number of cages is refused with
/// 409 MSG-GEN-09 (reason CAGES_LOCKED), after the fields are checked, in the preview as in the save; the same cages with another estimate are saved.
/// </summary>
public class TraceCorrectionCageLockTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private async Task<TracedRaft> ClosedAsync()
    {
        var t = await factory.TracedRaftAsync();
        await t.Owner.Client.CloseCycleAsync(t.CycleId);
        return t;
    }

    private static async Task AssertLockedAsync(HttpResponseMessage answer, string lotCode)
    {
        var refused = await answer.ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(("MSG-GEN-09", "CAGES_LOCKED", lotCode), (refused.Text("code"), refused.Text("reasonCode"), refused.Text("lotCode")));
    }

    [Theory]
    [InlineData("9")]
    [InlineData("7")]
    [InlineData("8.5")]
    public async Task A_trace_correction_with_another_number_of_cages_is_refused_and_changes_nothing(string cages)
    {
        var t = await ClosedAsync();
        var keepPhotoKeys = (await t.Owner.Client.GetHarvestLotAsync(t.LotId)).PhotoKeysOfLot();

        await AssertLockedAsync(await factory.SendLotTraceAsync(t.Owner.Client, t.LotId, HarvestFields.OfLanes(1) with { Cages = cages, EstimatedKg = "450" }), t.LotCode);
        await AssertLockedAsync(
            await t.Owner.Client.PreviewLotAsync(t.LotId, new { laneNumbers = new[] { 1 }, finishedLaneNumbers = Array.Empty<int>(), cageCount = decimal.Parse(cages, System.Globalization.CultureInfo.InvariantCulture), keepPhotoKeys, reason = TraceCorrectionTestKit.Reason }),
            t.LotCode);

        var row = await factory.LotRowAsync(t.LotId);
        Assert.Equal((8m, 400m), (row.CageCount, row.EstimatedKg));
        Assert.Empty(await factory.AuditRowsAsync(TraceCorrectionTestKit.LotAction, t.LotId));
    }

    [Fact]
    public async Task A_trace_correction_keeping_the_cages_is_saved_and_a_field_to_fix_is_named_before_the_lock()
    {
        var t = await ClosedAsync();

        var lanes = await (await factory.SendLotTraceAsync(t.Owner.Client, t.LotId, new HarvestFields { Lanes = ["99"], Cages = "9" })).ReadAsync(HttpStatusCode.BadRequest);
        Assert.Equal(("MSG-GEN-01", "Lanes"), (lanes.Text("code"), lanes.Text("field")));

        var saved = await (await factory.SendLotTraceAsync(t.Owner.Client, t.LotId, HarvestFields.OfLanes(1) with { Cages = "8", EstimatedKg = "450" })).ReadAsync(HttpStatusCode.OK);

        Assert.Equal((8m, 450m), (saved.GetProperty("lot").Kg("cageCount"), saved.GetProperty("lot").Kg("estimatedKg")));
        Assert.Single(await factory.AuditRowsAsync(TraceCorrectionTestKit.LotAction, t.LotId));
    }
}
