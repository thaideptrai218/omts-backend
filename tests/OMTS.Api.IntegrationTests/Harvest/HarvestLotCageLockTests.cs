using System.Net;
using Microsoft.EntityFrameworkCore;
using OMTS.Api.IntegrationTests.Cultivation;
using OMTS.Api.IntegrationTests.Farming;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Harvest;
using OMTS.Domain.Enums;

namespace OMTS.Api.IntegrationTests.Harvest;

/// <summary>
/// The cages counted at the harvest are the cages weighed at the port, so a recorded lot keeps them (owner decision of 30/11/2026): a correction that sends another number of cages is refused with
/// 409 MSG-GEN-09 (reason CAGES_LOCKED) after the fields are checked, and one that keeps the cages is saved as before.
/// </summary>
public class HarvestLotCageLockTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private static async Task AssertLockedAsync(HttpResponseMessage answer, string lotCode)
    {
        var refused = await answer.ReadAsync(HttpStatusCode.Conflict);
        Assert.Equal(("MSG-GEN-09", "CAGES_LOCKED", lotCode), (refused.Text("code"), refused.Text("reasonCode"), refused.Text("lotCode")));
    }

    private Task<int> CorrectionRowsAsync(Guid lotId) => factory.QueryAsync(db => db.AuditEvents.CountAsync(e => e.Action == "HarvestLot.Corrected" && e.RecordId == lotId));

    [Theory]
    [InlineData("9")]
    [InlineData("7")]
    [InlineData("1")]
    [InlineData("8.5")]
    [InlineData("8.01")]
    public async Task A_correction_with_another_number_of_cages_is_refused_and_changes_nothing(string cages)
    {
        var raft = await factory.SeededRaftAsync();
        var owner = raft.Owner.Client;
        var lot = await owner.HarvestLotAsync(raft.RaftId, HarvestFields.OfLanes(1));

        await AssertLockedAsync(await factory.SendCorrectionAsync(owner, lot.Id(), HarvestFields.OfLanes(1) with { Cages = cages, EstimatedKg = "450" }), lot.Text("lotCode"));

        var read = await owner.GetHarvestLotAsync(lot.Id());
        Assert.Equal((8m, 400m), (read.Kg("cageCount"), read.Kg("estimatedKg")));
        Assert.Equal(0, await CorrectionRowsAsync(lot.Id()));
    }

    [Fact]
    public async Task A_correction_keeping_the_cages_is_saved_with_the_other_fields_changed()
    {
        var raft = await factory.SeededRaftAsync(1, 2);
        var owner = raft.Owner.Client;
        var lot = await owner.HarvestLotAsync(raft.RaftId, HarvestFields.OfLanes(1));

        var saved = (await factory.CorrectLotAsync(owner, lot.Id(), HarvestFields.OfLanes(1, 2) with { Cages = "8", EstimatedKg = "380.5" })).GetProperty("lot");

        Assert.Equal((8m, 380.5m), (saved.Kg("cageCount"), saved.Kg("estimatedKg")));
        Assert.Equal([1, 2], saved.Numbers("laneNumbers"));
        Assert.Equal(1, await CorrectionRowsAsync(lot.Id()));
    }

    [Fact]
    public async Task The_lock_is_checked_after_the_fields_so_a_field_to_fix_is_named_first()
    {
        var raft = await factory.SeededRaftAsync();
        var owner = raft.Owner.Client;
        var lot = await owner.HarvestLotAsync(raft.RaftId, HarvestFields.OfLanes(1));

        var lanes = await (await factory.SendCorrectionAsync(owner, lot.Id(), new HarvestFields { Lanes = ["99"], Cages = "9" })).ReadAsync(HttpStatusCode.BadRequest);
        var estimate = await (await factory.SendCorrectionAsync(owner, lot.Id(), new HarvestFields { Lanes = ["1"], Cages = "9", EstimatedKg = "abc" })).ReadAsync(HttpStatusCode.BadRequest);
        var reason = await (await factory.SendCorrectionAsync(owner, lot.Id(), new HarvestFields { Lanes = ["1"], Cages = "9" }, reason: null)).ReadAsync(HttpStatusCode.BadRequest);

        Assert.Equal([("MSG-GEN-01", "Lanes"), ("MSG-GEN-01", "Estimated kg"), ("MSG-GEN-01", "Reason")], new[] { lanes, estimate, reason }.Select(r => (r.Text("code"), r.Text("field"))));
    }

    [Fact]
    public async Task A_lot_recorded_with_a_part_of_a_cage_before_the_rule_keeps_it_and_cannot_change_it()
    {
        var raft = await factory.SeededRaftAsync();
        var owner = raft.Owner.Client;
        var lot = await owner.HarvestLotAsync(raft.RaftId, HarvestFields.OfLanes(1));
        await factory.UpdateAsync<HarvestLot>(lot.Id(), l => (l.CageCount, l.EstimatedKg) = (7.5m, 375m));

        var kept = (await factory.CorrectLotAsync(owner, lot.Id(), HarvestFields.OfLanes(1) with { Cages = "7.5", EstimatedKg = "380" })).GetProperty("lot");
        Assert.Equal((7.5m, 380m), (kept.Kg("cageCount"), kept.Kg("estimatedKg")));

        await AssertLockedAsync(await factory.SendCorrectionAsync(owner, lot.Id(), HarvestFields.OfLanes(1) with { Cages = "8" }), lot.Text("lotCode"));
        await AssertLockedAsync(await factory.SendCorrectionAsync(owner, lot.Id(), HarvestFields.OfLanes(1) with { Cages = "7" }), lot.Text("lotCode"));
        Assert.Equal(7.5m, (await owner.GetHarvestLotAsync(lot.Id())).Kg("cageCount"));
    }

    [Fact]
    public async Task A_closed_lot_has_its_cages_locked_too()
    {
        var raft = await factory.SeededRaftAsync();
        var owner = raft.Owner.Client;
        var lot = await owner.HarvestLotAsync(raft.RaftId, HarvestFields.OfLanes(1));
        await factory.UpdateAsync<HarvestLot>(lot.Id(), l =>
        {
            l.StatusId = StatusIds.HarvestLot.Closed;
            l.CloseDate = FarmingTestKit.Today;
            l.LeftoverKg = 100m;
            l.CloseReason = HarvestLotCloseReason.Unsold;
        });

        await AssertLockedAsync(await factory.SendCorrectionAsync(owner, lot.Id(), HarvestFields.OfLanes(1) with { Cages = "9" }), lot.Text("lotCode"));
        await factory.CorrectLotAsync(owner, lot.Id(), HarvestFields.OfLanes(1) with { Cages = "8", EstimatedKg = "450" });
    }
}
