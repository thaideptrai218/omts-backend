namespace OMTS.Domain.Entities.Harvest;

/// <summary>
/// One cage as the trader of the lot weighed it on their own phone, beside the cooperative (owner decision of 24/11/2026): both weigh every cage, the two lists are compared cage number by cage number
/// (owner decision of 30/11/2026), and the cooperative's cages stay the official weighing. The trader's cages change no kg of the lot and nothing on the ledger; they only show where the two sides differ.
/// Stored with the cooperative's cages (<see cref="WeighedCage"/>); <see cref="WeighedCage.WeighedByAccountId"/> is the trader account.
/// </summary>
public class HarvestLotTraderCage : WeighedCage
{
    public HarvestLotWeighingSheet Sheet { get; set; } = null!;
}
