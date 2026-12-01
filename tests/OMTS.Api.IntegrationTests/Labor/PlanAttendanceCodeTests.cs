using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using OMTS.Application.Common.Interfaces.Identity;
using OMTS.Infrastructure.Identity;

namespace OMTS.Api.IntegrationTests.Labor;

/// <summary>Owner decision of 29/11/2026: the attendance code of a work-day plan is signed, names its plan and its action, and works for 30 seconds only.</summary>
public class PlanAttendanceCodeTests
{
    private sealed class MovableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (HmacPlanAttendanceCodes Codes, MovableClock Clock, JwtOptions Jwt) Create(JwtOptions? jwt = null)
    {
        jwt ??= new JwtOptions { SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)) };
        var clock = new MovableClock(new DateTimeOffset(2026, 11, 29, 1, 0, 0, TimeSpan.Zero));
        return (new HmacPlanAttendanceCodes(Options.Create(jwt), clock), clock, jwt);
    }

    [Fact]
    public void A_code_names_its_plan_action_and_session_until_it_expires_after_30_seconds_and_a_15_second_grace()
    {
        var (codes, clock, _) = Create();
        var (plan, session) = (Guid.NewGuid(), Guid.NewGuid());

        var checkIn = codes.Issue(plan, session, isCheckIn: true);
        var checkOut = codes.Issue(plan, session, isCheckIn: false);

        Assert.Equal(clock.Now.AddSeconds(30), checkIn.ExpiresAt);
        Assert.Equal(new PlanAttendanceCodeContent(plan, true, session), codes.Read(checkIn.Code));
        Assert.Equal(new PlanAttendanceCodeContent(plan, false, session), codes.Read(checkOut.Code));
        // Current for its 30 seconds and the grace after them, so a scan that took a moment to arrive still counts.
        clock.Now = clock.Now.AddSeconds(44);
        Assert.False(codes.Read(checkIn.Code)!.Expired);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.True(codes.Read(checkIn.Code)!.Expired);
        // A genuine code is still read when it is long past, marked expired, so the refusal can be kept with its session.
        clock.Now = clock.Now.AddHours(2);
        Assert.Equal(new PlanAttendanceCodeContent(plan, true, session, Expired: true), codes.Read(checkIn.Code));
    }

    [Fact]
    public void A_changed_foreign_or_employee_code_is_not_read()
    {
        var (codes, clock, jwt) = Create();
        var (other, _, _) = Create();
        var code = codes.Issue(Guid.NewGuid(), Guid.NewGuid(), isCheckIn: true).Code;
        var parts = code.Split('.');

        // The action, the plan and the session are signed: a check-in code is not turned into a check-out code, nor moved to another plan or session.
        Assert.Null(codes.Read($"{parts[0]}.{parts[1]}.{parts[2]}.OUT.{parts[4]}.{parts[5]}"));
        Assert.Null(codes.Read($"{parts[0]}.{Guid.NewGuid():N}.{parts[2]}.{parts[3]}.{parts[4]}.{parts[5]}"));
        Assert.Null(codes.Read($"{parts[0]}.{parts[1]}.{Guid.NewGuid():N}.{parts[3]}.{parts[4]}.{parts[5]}"));
        Assert.Null(codes.Read($"{parts[0]}.{parts[1]}.{parts[2]}.{parts[3]}.{long.Parse(parts[4]) + 3600}.{parts[5]}"));
        Assert.Null(codes.Read(code[..^1] + (code[^1] == '0' ? '1' : '0')));
        Assert.Null(other.Read(code));
        Assert.Null(codes.Read(null));
        Assert.Null(codes.Read("https://example.com/qr"));
        // The code of before the sessions has no session part and is not read.
        Assert.Null(codes.Read($"{parts[0]}.{parts[1]}.{parts[3]}.{parts[4]}.{parts[5]}"));
        // The employee's own code of LABOR-07, signed with the same key, is not a plan code.
        Assert.Null(codes.Read(new HmacAttendanceQrCodes(Options.Create(jwt), clock).Issue(Guid.NewGuid()).Code));
        Assert.NotNull(codes.Read($" {code} "));
    }

    [Fact]
    public void A_device_id_is_kept_as_a_keyed_hash_that_is_stable_for_a_key_and_is_not_the_id()
    {
        var jwt = new JwtOptions { SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)) };
        var hasher = new HmacAttendanceDeviceHasher(Options.Create(jwt));
        var another = new HmacAttendanceDeviceHasher(Options.Create(new JwtOptions { SigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(64)) }));

        var hash = hasher.Hash("device-1");

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.Equal(hash, hasher.Hash("device-1"));
        Assert.NotEqual(hash, hasher.Hash("device-2"));
        Assert.NotEqual(hash, another.Hash("device-1"));
        Assert.DoesNotContain("device-1", hash);
        // Not a plain SHA-256 of the id: a guessed id cannot be checked against the stored value without the server key.
        Assert.NotEqual(Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("device-1"))).ToLowerInvariant(), hash);
    }
}
