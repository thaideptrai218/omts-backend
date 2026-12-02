namespace OMTS.Application.Features.Harvest;

/// <summary>Where the weighing of a lot of a trader stands between the cooperative and the trader (owner decision of 02/12/2026).</summary>
public enum LotWeighingStage
{
    /// <summary>The cooperative has not completed the weighing yet, or a cage changed since it was completed.</summary>
    Weighing = 1,

    /// <summary>The weighing is completed and so sent: the trader agrees, or reports the cages weighed wrong.</summary>
    AwaitingTrader = 2,

    /// <summary>The trader reported cages weighed wrong: the cooperative weighs each again or keeps its kg with a reason, then sends the weighing again.</summary>
    AwaitingCooperative = 3,

    /// <summary>The trader agreed to the weighing the lot has now.</summary>
    Agreed = 4,
}
