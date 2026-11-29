using OMTS.Application.Features.Harvest.Plans;

namespace OMTS.Application.UnitTests.Features.Harvest;

/// <summary>The shape of a saved plan: what a line may ask of its work-day plan (the people needed and the person in charge).</summary>
public sealed class HarvestPlanEntryReaderTests
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 7, 0, 0, TimeSpan.FromHours(7));

    private static SaveHarvestPlanRequest Plan(params SaveHarvestPlanLineRequest[] lines) => new(null, At, null, [Guid.NewGuid()], lines, null);

    [Fact]
    public void A_line_carries_the_people_needed_and_the_person_in_charge_to_the_entries()
    {
        var raft = Guid.NewGuid();
        var inCharge = Guid.NewGuid();

        var (entries, invalid) = HarvestPlanEntryReader.Read(Plan(new SaveHarvestPlanLineRequest(null, raft, null, 3, null, 5, inCharge)));

        Assert.Empty(invalid);
        var line = Assert.Single(entries!.Lines);
        Assert.Equal((raft, 5, inCharge), (line.RaftId, line.RequiredPeople, line.ResponsibleAccountId));
    }

    [Fact]
    public void A_line_without_a_person_in_charge_leaves_it_to_the_default()
    {
        var (entries, invalid) = HarvestPlanEntryReader.Read(Plan(new SaveHarvestPlanLineRequest(null, Guid.NewGuid(), null, 3, null)));

        Assert.Empty(invalid);
        Assert.Null(entries!.Lines[0].ResponsibleAccountId);
    }

    [Fact]
    public void An_empty_id_is_not_a_person_in_charge()
    {
        var (entries, invalid) = HarvestPlanEntryReader.Read(Plan(new SaveHarvestPlanLineRequest(null, Guid.NewGuid(), null, 3, null, null, Guid.Empty)));

        Assert.Null(entries);
        Assert.Equal(["Line 1 responsible"], invalid);
    }
}
