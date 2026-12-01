using OMTS.Application.Common.Concurrency;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Labor;
using OMTS.Application.UnitTests.Features.Purchasing;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Domain.Entities.Identity;

namespace OMTS.Application.UnitTests.Features.Labor;

/// <summary>The Owner sets the location rules of the attendance sessions (owner decisions of 01/12/2026): 150 m, 15 minutes and a required position until changed.</summary>
public sealed class AttendanceLocationSettingsServiceTests
{
    private sealed class Catalog : IStatusCatalog
    {
        public string CodeOf(int statusId) => $"S{statusId}";

        public string DisplayNameOf(int statusId) => $"Status {statusId}";
    }

    private sealed class Uow : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(++Saves);

        public Task ReloadAsync(object entity, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void DiscardChanges()
        {
        }

        public void ExpectRowVersion(OMTS.Domain.Common.AuditableEntity entity, byte[] rowVersion)
        {
        }

        public void MarkChanged(OMTS.Domain.Common.AuditableEntity entity)
        {
        }
    }

    private static (AttendanceLocationSettingsService Service, Cooperative Cooperative, Uow Uow) Build()
    {
        var cooperative = new Cooperative();
        var uow = new Uow();
        var user = new FakeCurrentUser(Guid.NewGuid());
        var accounts = StubProxy.Create<IAccountRepository>(_ => { });
        var cooperatives = StubProxy.Create<ICooperativeRepository>(h => h["GetCurrentAsync"] = _ => cooperative);
        var audit = new AuditLogService(new FakeAuditEventRepository(), user, new Catalog(), new MutableTimeProvider(DateTimeOffset.UnixEpoch));
        return (new AttendanceLocationSettingsService(cooperatives, new RowVersionGuard(accounts, uow), audit, uow), cooperative, uow);
    }

    [Fact]
    public async Task A_new_cooperative_has_150_metres_15_minutes_and_a_required_position()
    {
        var (service, _, _) = Build();

        var view = (await service.GetAsync(default)).Value!;

        Assert.Equal((150, 15, true), (view.RadiusMeters, view.SessionMinutes, view.RequireLocation));
    }

    [Fact]
    public async Task The_owner_saves_the_rules_and_a_session_opened_afterwards_takes_them()
    {
        var (service, cooperative, uow) = Build();
        var version = (await service.GetAsync(default)).Value!.RowVersion;

        var saved = await service.UpdateAsync(new UpdateAttendanceLocationSettingsRequest(300, 30, false, version), default);

        Assert.True(saved.IsSuccess);
        Assert.Equal((300, 30, false), (cooperative.AttendanceRadiusMeters, cooperative.AttendanceSessionMinutes, cooperative.AttendanceRequireLocation));
        Assert.Equal((300, 30, false), (saved.Value!.Settings.RadiusMeters, saved.Value.Settings.SessionMinutes, saved.Value.Settings.RequireLocation));
        Assert.Equal(1, uow.Saves);
    }

    [Theory]
    [InlineData(9, 15, true, "Radius")]
    [InlineData(5001, 15, true, "Radius")]
    [InlineData(null, 15, true, "Radius")]
    [InlineData(150, 0, true, "Session minutes")]
    [InlineData(150, 241, true, "Session minutes")]
    [InlineData(150, 15, null, "Require location")]
    public async Task Values_outside_the_limits_are_refused_and_nothing_is_saved(int? radius, int? minutes, bool? require, string field)
    {
        var (service, cooperative, uow) = Build();
        var version = (await service.GetAsync(default)).Value!.RowVersion;

        var result = await service.UpdateAsync(new UpdateAttendanceLocationSettingsRequest(radius, minutes, require, version), default);

        Assert.Equal(field, result.Error!.Details!["field"]);
        Assert.Equal((150, 15, true), (cooperative.AttendanceRadiusMeters, cooperative.AttendanceSessionMinutes, cooperative.AttendanceRequireLocation));
        Assert.Equal(0, uow.Saves);
    }
}
