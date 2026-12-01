using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Identity;

namespace OMTS.Infrastructure.Identity;

/// <summary>HMAC-SHA256 of the device id with a key derived from the JWT signing key (never the key itself) under its own label, as lower-case hex.</summary>
internal sealed class HmacAttendanceDeviceHasher(IOptions<JwtOptions> options) : IAttendanceDeviceHasher
{
    public string Hash(string deviceId)
    {
        var key = HMACSHA256.HashData(options.Value.CreateSigningKey().Key, "omts-attendance-device"u8);
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(deviceId))).ToLowerInvariant();
    }
}
