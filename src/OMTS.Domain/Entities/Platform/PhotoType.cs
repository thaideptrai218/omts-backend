namespace OMTS.Domain.Entities.Platform;

/// <summary>A kind of photo. The rows are fixed by the code (<see cref="PhotoTypeIds"/>) and change only through migrations.</summary>
public class PhotoType
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}

/// <summary>The kinds of photo. The ids are stored on every photo: never renumber or reuse one.</summary>
public static class PhotoTypeIds
{
    public const int Raft = 1;
    public const int LaneIncident = 2;
    public const int NurseryStart = 3;
    public const int NurseryCompletion = 4;
    public const int Seeding = 5;
    public const int CyclePlan = 6;
    public const int CultivationLog = 7;
    public const int HarvestLot = 8;
    public const int QualityClaim = 9;
    public const int InputItem = 10;
    public const int Product = 11;
    public const int Landing = 12;
}
