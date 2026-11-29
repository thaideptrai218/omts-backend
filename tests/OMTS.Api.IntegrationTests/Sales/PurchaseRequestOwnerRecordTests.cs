using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OMTS.Api.IntegrationTests.Infrastructure;
using OMTS.Api.IntegrationTests.Purchasing;
using OMTS.Application.Features.Notifications;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;
using static OMTS.Api.IntegrationTests.Infrastructure.AcsTestKit;
using static OMTS.Api.IntegrationTests.Sales.PurchaseRequestTestKit;

namespace OMTS.Api.IntegrationTests.Sales;

/// <summary>
/// OMTS-223: the Cooperative Owner records requests for customers who order by phone or in person, next to those traders send in the
/// app, with the price per cage agreed. Such a request goes on as one sent in the app, and the Owner cancels it with a reason (SALE-02).
/// </summary>
public class PurchaseRequestOwnerRecordTests(AuthApiFactory factory) : IClassFixture<AuthApiFactory>
{
    private const string Staff = "/api/purchase-requests";

    [Fact]
    public async Task The_owner_records_a_request_for_a_customer_outside_the_app_with_its_price_and_a_phone_order()
    {
        var (owner, ownerId, productId) = await WorldAsync();
        var customer = await owner.CreateCustomerAsync("Chị Lan " + NewCode());

        var body = await (await RecordAsync(owner, customer.Id(), productId, 30, 1_250_000m, "  Gọi điện đặt ")).ReadAsync(HttpStatusCode.Created);

        Assert.Equal("MSG-GEN-05", body.Text("messageCode"));
        Assert.False(body.GetProperty("replayed").GetBoolean());
        var request = body.GetProperty("request");
        Assert.Equal(StatusIds.PurchaseRequest.AwaitingResponse, request.GetProperty("statusId").GetInt32());
        Assert.Equal(customer.Id(), request.GetProperty("customer").GetProperty("id").GetGuid());
        Assert.Equal((30, 1_250_000m, "Gọi điện đặt"), (request.GetProperty("requestedCages").GetInt32(), request.GetProperty("pricePerCage").GetDecimal(), request.Text("note")));
        Assert.True(request.GetProperty("placedByCooperative").GetBoolean());
        Assert.True(request.GetProperty("canCancel").GetBoolean());

        var saved = await factory.DbAsync(db => db.PurchaseRequests.FindAsync(request.Id()).AsTask());
        Assert.Equal(ownerId, saved!.PlacedByAccountId);
        var order = await factory.DbAsync(db => db.SalesOrders.FindAsync(request.GetProperty("salesOrderId").GetGuid()).AsTask());
        Assert.Equal(SalesOrderSource.Phone, order!.Source);
        // The Owner is not told of the Owner's own action.
        Assert.DoesNotContain((await factory.NotificationRowsAsync(request.Id())).OfType(NotificationTypes.PurchaseRequestNew), n => n.RecipientAccountId == ownerId);
    }

    [Fact]
    public async Task A_retry_answers_the_saved_request_and_a_changed_one_is_refused()
    {
        var (owner, _, productId) = await WorldAsync();
        var customer = await owner.CreateCustomerAsync();
        var operation = Guid.NewGuid();

        var first = (await (await RecordAsync(owner, customer.Id(), productId, operation: operation)).ReadAsync(HttpStatusCode.Created)).GetProperty("request");
        var again = await (await RecordAsync(owner, customer.Id(), productId, operation: operation)).ReadAsync(HttpStatusCode.OK);

        Assert.True(again.GetProperty("replayed").GetBoolean());
        Assert.Equal(first.Id(), again.GetProperty("request").Id());
        Assert.Equal(["Client operation"], await (await RecordAsync(owner, customer.Id(), productId, cages: 31, operation: operation)).InvalidFieldsAsync());
    }

    [Fact]
    public async Task The_owner_cancels_only_a_request_the_owner_recorded_and_gives_a_reason()
    {
        var (owner, _, productId) = await WorldAsync();
        var customer = await owner.CreateCustomerAsync();
        var recorded = (await (await RecordAsync(owner, customer.Id(), productId)).ReadAsync(HttpStatusCode.Created)).GetProperty("request");

        Assert.Equal(["Reason"], await (await OwnerCancelAsync(owner, recorded, " ")).InvalidFieldsAsync());
        var cancelled = await (await OwnerCancelAsync(owner, recorded)).ReadAsync(HttpStatusCode.OK);

        Assert.Equal(StatusIds.PurchaseRequest.Cancelled, cancelled.GetProperty("statusId").GetInt32());
        Assert.Equal("Khách gọi báo hủy", cancelled.Text("cancelReason"));
        var order = await factory.DbAsync(db => db.SalesOrders.FindAsync(recorded.GetProperty("salesOrderId").GetGuid()).AsTask());
        Assert.Equal(StatusIds.SalesOrder.Cancelled, order!.StatusId);

        // A request the trader sent stays the trader's to cancel: the Owner declines it instead.
        var trader = await factory.TraderAsync();
        var sent = await trader.Client.PlaceAsync(productId);
        Assert.Equal(HttpStatusCode.Conflict, (await OwnerCancelAsync(owner, await owner.ViewedByStaffAsync(sent.Id()))).StatusCode);
    }

    [Fact]
    public async Task Only_the_owner_records_and_only_for_a_customer_in_use()
    {
        var (owner, _, productId) = await WorldAsync();
        var trader = await factory.TraderAsync();
        var manager = await factory.ZoneManagerAsync(await factory.AddZoneAsync(NewCode()));
        var customer = await owner.CreateCustomerAsync();

        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(manager, customer.Id(), productId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await RecordAsync(trader.Client, customer.Id(), productId)).StatusCode);
        Assert.Equal(["Customer"], await (await RecordAsync(owner, Guid.NewGuid(), productId)).InvalidFieldsAsync());
        Assert.Equal(["Customer"], await (await RecordAsync(owner, null, productId)).InvalidFieldsAsync());
        // A discontinued profile is not a usable choice, as a discontinued product is not (400 MSG-GEN-09 with its status).
        (await owner.PostAsync($"/api/customers/{customer.Id()}/discontinue", null)).EnsureSuccessStatusCode();
        var refused = await RecordAsync(owner, customer.Id(), productId);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("MSG-GEN-09", (await refused.ReadAsync(HttpStatusCode.BadRequest)).Text("code"));
    }

    private async Task<(HttpClient Owner, Guid OwnerId, Guid ProductId)> WorldAsync()
    {
        var owner = await factory.PurchasingOwnerAsync();
        var ownerId = (await (await owner.GetAsync("/api/me")).ReadAsync(HttpStatusCode.OK)).GetProperty("accountId").GetGuid();
        var product = await (await owner.PostAsJsonAsync("/api/products", new
        {
            name = $"Hàu {NewCode()}",
            unitPrice = 60_000,
            units = new object[] { new { unitName = "Lồng", factor = 25, salePrice = 1_500_000m } },
        })).ReadAsync(HttpStatusCode.Created);
        return (owner, ownerId, product.GetProperty("product").Id());
    }

    private static Task<HttpResponseMessage> RecordAsync(
        HttpClient client, Guid? customerId, Guid? productId, int? cages = 30, decimal? pricePerCage = null, string? note = null, Guid? operation = null) =>
        client.PostAsJsonAsync(Staff, new { customerId, productId, requestedCages = cages, pickupDate = Today.AddDays(2), note, clientOperationId = operation, pricePerCage });

    private static Task<HttpResponseMessage> OwnerCancelAsync(HttpClient owner, JsonElement request, string? reason = "Khách gọi báo hủy") =>
        owner.PostAsJsonAsync($"{Staff}/{request.Id()}/cancel", new { reason, rowVersion = request.RowVersion() });
}
