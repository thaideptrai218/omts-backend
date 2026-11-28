using System.Net.Http.Json;
using System.Text.Json;
using OMTS.Domain.Entities.Labor;
using OMTS.Domain.Enums;

namespace OMTS.Api.IntegrationTests.Infrastructure;

/// <summary>Fixture of the plan a purchase request's staffing is made on: the older plan of one raft and one job type, written straight to the database.</summary>
public static class WorkPlanTestKit
{
    public static async Task<Guid> PurchasePlanAsync(AuthApiFactory factory, HttpClient owner, Guid raftId, Guid zoneId, Guid jobId, DateOnly day, Guid purchaseId)
    {
        var who = await owner.GetFromJsonAsync<JsonElement>("/api/me");
        var accountId = who.GetProperty("accountId").GetGuid();
        return await PurchasePlanAsync(factory, accountId, accountId, raftId, zoneId, jobId, day, purchaseId);
    }

    public static async Task<Guid> PurchasePlanAsync(AuthApiFactory factory, Guid creatorId, Guid responsibleId, Guid raftId, Guid zoneId, Guid jobId, DateOnly day, Guid purchaseId)
    {
        var plan = new WorkDayPlan
        {
            Code = $"KNL{Random.Shared.Next(100000, 999999)}",
            Kind = WorkDayPlanKind.Seeding,
            Status = WorkDayPlanStatus.Staffing,
            WorkDate = day,
            ZoneId = zoneId,
            RaftId = raftId,
            JobTypeId = jobId,
            PurchaseRequestId = purchaseId,
            CreatorAccountId = creatorId,
            ResponsibleAccountId = responsibleId,
            ClientOperationId = Guid.NewGuid(),
        };
        await factory.UseDbAsync(db => db.Set<WorkDayPlan>().Add(plan));
        return plan.Id;
    }
}
