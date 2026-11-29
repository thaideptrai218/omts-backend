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
    public void A_code_names_its_plan_and_action_until_it_expires_after_30_seconds()
    {
        var (codes, clock, _) = Create();
        var plan = Guid.NewGuid();

        var checkIn = codes.Issue(plan, isCheckIn: true);
        var checkOut = codes.Issue(plan, isCheckIn: false);

        Assert.Equal(clock.Now.AddSeconds(30), checkIn.ExpiresAt);
        Assert.Equal(new PlanAttendanceCodeContent(plan, true), codes.Read(checkIn.Code));
        Assert.Equal(new PlanAttendanceCodeContent(plan, false), codes.Read(checkOut.Code));
        clock.Now = clock.Now.AddSeconds(29);
        Assert.NotNull(codes.Read(checkIn.Code));
        clock.Now = clock.Now.AddSeconds(1);
        Assert.Null(codes.Read(checkIn.Code));
    }

    [Fact]
    public void A_changed_foreign_or_employee_code_is_not_read()
    {
        var (codes, clock, jwt) = Create();
        var (other, _, _) = Create();
        var code = codes.Issue(Guid.NewGuid(), isCheckIn: true).Code;
        var parts = code.Split('.');

        // The action is signed: a check-in code is not turned into a check-out code.
        Assert.Null(codes.Read($"{parts[0]}.{parts[1]}.OUT.{parts[3]}.{parts[4]}"));
        Assert.Null(codes.Read($"{parts[0]}.{Guid.NewGuid():N}.{parts[2]}.{parts[3]}.{parts[4]}"));
        Assert.Null(codes.Read($"{parts[0]}.{parts[1]}.{parts[2]}.{long.Parse(parts[3]) + 3600}.{parts[4]}"));
        Assert.Null(codes.Read(code[..^1] + (code[^1] == '0' ? '1' : '0')));
        Assert.Null(other.Read(code));
        Assert.Null(codes.Read(null));
        Assert.Null(codes.Read("https://example.com/qr"));
        // The employee's own code of LABOR-07, signed with the same key, is not a plan code.
        Assert.Null(codes.Read(new HmacAttendanceQrCodes(Options.Create(jwt), clock).Issue(Guid.NewGuid()).Code));
        Assert.NotNull(codes.Read($" {code} "));
    }
}
