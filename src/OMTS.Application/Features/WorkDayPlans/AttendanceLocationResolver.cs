using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Models;

namespace OMTS.Application.Features.WorkDayPlans;

/// <summary>What the Zalo exchange of a location token gave: a position, no token sent, a token Zalo did not accept (or one of another Zalo user), or Zalo not answering.</summary>
public enum ResolvedLocationStatus
{
    Found,
    Missing,
    Rejected,
    Unavailable,
}

public sealed record ResolvedLocation(ResolvedLocationStatus Status, decimal Latitude = 0, decimal Longitude = 0)
{
    public static readonly ResolvedLocation Missing = new(ResolvedLocationStatus.Missing);
    public static readonly ResolvedLocation Rejected = new(ResolvedLocationStatus.Rejected);
    public static readonly ResolvedLocation Unavailable = new(ResolvedLocationStatus.Unavailable);
}

/// <summary>
/// The position of the caller from the <c>getLocation</c> token of the Zalo Mini App, exchanged on the server with the App secret (the position comes from Zalo, not from the app). When the account of the caller is
/// linked to Zalo the access token must be that Zalo user's, so a token of someone else's phone is not taken; tokens are never logged or kept.
/// </summary>
public sealed class AttendanceLocationResolver(IZaloOpenApi zalo, IAccountRepository accounts)
{
    private const int MaxTokenLength = 4096;

    /// <param name="accountId">The account whose Zalo link the access token is checked against; null when the caller has no account.</param>
    /// <param name="requireLink">True: an account that is not linked to Zalo cannot give a position (the person in charge). False: the check is made only when the account is linked (an employee).</param>
    public async Task<ResolvedLocation> ResolveAsync(Guid? accountId, string? accessToken, string? locationToken, bool requireLink, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(locationToken))
        {
            return ResolvedLocation.Missing;
        }

        if (accessToken.Length > MaxTokenLength || locationToken.Length > MaxTokenLength)
        {
            return ResolvedLocation.Rejected;
        }

        var linked = accountId is { } id ? (await accounts.GetByIdAsync(id, cancellationToken))?.ZaloAccountId : null;
        if (linked is null && requireLink)
        {
            return ResolvedLocation.Rejected;
        }

        if (linked is not null)
        {
            var identity = await zalo.GetUserIdAsync(accessToken, cancellationToken);
            if (identity.Outcome == ZaloLookupOutcome.Unavailable)
            {
                return ResolvedLocation.Unavailable;
            }

            if (identity.Outcome != ZaloLookupOutcome.Found || identity.Value != linked)
            {
                return ResolvedLocation.Rejected;
            }
        }

        var location = await zalo.GetLocationAsync(accessToken, locationToken, cancellationToken);
        return location.Outcome switch
        {
            ZaloLookupOutcome.Found when location.Latitude is >= -90 and <= 90 && location.Longitude is >= -180 and <= 180
                => new ResolvedLocation(ResolvedLocationStatus.Found, location.Latitude.Value, location.Longitude.Value),
            ZaloLookupOutcome.Unavailable => ResolvedLocation.Unavailable,
            _ => ResolvedLocation.Rejected,
        };
    }
}
