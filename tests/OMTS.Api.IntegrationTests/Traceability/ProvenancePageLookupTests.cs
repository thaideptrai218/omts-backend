using System.Net;
using System.Text.Json;
using OMTS.Api.IntegrationTests.Infrastructure;
using static OMTS.Api.IntegrationTests.Sales.SalesInvoiceSendingTestKit;
using static OMTS.Api.IntegrationTests.Sales.SalesInvoiceTestKit;

namespace OMTS.Api.IntegrationTests.Traceability;

/// <summary>The lookup by typed invoice code gives the QR token without logging in, and nothing for a code no invoice has.</summary>
public class ProvenancePageLookupTests
{
    [Fact]
    public async Task A_typed_invoice_code_gives_the_qr_token_of_that_invoice()
    {
        using var api = new AuthApiFactory();
        var sale = await api.SaleSetupAsync();
        var (invoice, token) = await sale.SoldWithQrCodeAsync((sale.LotId, 10m));
        var client = api.CreateClient();

        var found = await client.GetAsync($"api/public/trace-lookup/{invoice.GetProperty("code").GetString()!.ToLowerInvariant()}");
        var missing = await client.GetAsync("api/public/trace-lookup/HD999999");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.NotFound), (found.StatusCode, missing.StatusCode));
        Assert.Equal(token, JsonDocument.Parse(await found.Content.ReadAsStringAsync()).RootElement.GetProperty("qrToken").GetString());
    }
}
