namespace OMTS.Domain.Enums;

/// <summary>How the cooperative answered a cage the trader reported wrong (owner decision of 02/12/2026).</summary>
public enum CageDisputeAnswer
{
    /// <summary>The cooperative weighed the cage again, weighed one it had left out, or took it off the sheet: its kg changed.</summary>
    Reweighed = 1,

    /// <summary>The cooperative kept its kg, or still leaves the cage out, with a reason.</summary>
    Kept = 2,
}
