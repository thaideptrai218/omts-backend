using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Identity;

namespace OMTS.Infrastructure.Identity;

/// <summary>
/// "OMTS-PLAN.{planId}.{IN|OUT}.{expiryUnixSeconds}.{mac}": HMAC-SHA256 of the first four parts with a key derived from the JWT signing key (never the key itself), with
/// another label than the employee's attendance code, so one is never read as the other. It is read only while the expiry is in the future.
/// </summary>
internal sealed class HmacPlanAttendanceCodes(IOptions<JwtOptions> options, TimeProvider timeProvider) : IPlanAttendanceCodes
{
    private const string Prefix = "OMTS-PLAN";
    private const string CheckIn = "IN";
    private const string CheckOut = "OUT";
    private const long ClockSkewSeconds = 5;

    public PlanAttendanceCode Issue(Guid planId, bool isCheckIn)
    {
        var expiresAt = timeProvider.GetUtcNow().Add(IPlanAttendanceCodes.Lifetime);
        var body = $"{Prefix}.{planId:N}.{(isCheckIn ? CheckIn : CheckOut)}.{expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}";
        return new PlanAttendanceCode($"{body}.{Mac(body)}", expiresAt);
    }

    public PlanAttendanceCodeContent? Read(string? code)
    {
        var parts = code?.Trim().Split('.');
        if (parts is not [Prefix, var id, var action and (CheckIn or CheckOut), var expiry, var mac]
            || !Guid.TryParseExact(id, "N", out var planId)
            || !long.TryParse(expiry, NumberStyles.None, CultureInfo.InvariantCulture, out var expiresAt))
        {
            return null;
        }

        var expected = Mac($"{Prefix}.{id}.{action}.{expiry}");
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(mac)))
        {
            return null;
        }

        // Current: not past its expiry, and not issued in the future (an expiry further away than one lifetime, with a few seconds of clock skew, was not made by Issue now).
        var now = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        return now < expiresAt && expiresAt <= now + (long)IPlanAttendanceCodes.Lifetime.TotalSeconds + ClockSkewSeconds
            ? new PlanAttendanceCodeContent(planId, action == CheckIn)
            : null;
    }

    private string Mac(string body)
    {
        var key = HMACSHA256.HashData(options.Value.CreateSigningKey().Key, "omts-plan-attendance-qr"u8);
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(body)));
    }
}
