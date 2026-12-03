using OMTS.Domain.Enums;
using OMTS.Domain.Entities.Platform;

namespace OMTS.Domain.Entities.Identity;

/// <summary>A picture the Cooperative Owner shows on the public introduction page of the cooperative.</summary>
public class LandingPhoto() : Photo(PhotoTypeIds.Landing)
{
    public LandingSection Section { get; set; }
}
