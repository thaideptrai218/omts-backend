using OMTS.Application.Common;
using OMTS.Application.Features.Authorization;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.CashBook;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Labor.Payrolls;
using OMTS.Application.Features.Purchasing.Issues;
using OMTS.Application.Features.Purchasing.Payments;
using OMTS.Application.Features.Purchasing.Receipts;
using OMTS.Application.Features.Sales.Disposals;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.Features.Sales.Payments;
using OMTS.Application.Features.WorkDayPlans;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Authorization;

/// <summary>
/// Who stamps a document: only the Cooperative Owner names the person and the time of one. Anyone else is the person of what they save, at the time of the save on a new document and at the
/// time already saved on an edit; the request fields that would say otherwise are dropped.
/// </summary>
public sealed class DocumentStampPolicyTests
{
    // 14:30 on 30/11/2026 at UTC+7.
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 14, 30, 0, TimeSpan.FromHours(7));
    private static readonly DateTimeOffset Chosen = new(2026, 11, 1, 8, 0, 0, TimeSpan.FromHours(7));
    private static readonly Guid Other = Guid.NewGuid();

    private static DocumentStampPolicy PolicyOf(AccountAccess access) => new(ZoneAccessKit.Guard(access), new FixedTimeProvider(Now));

    private static AccountAccess Accountant() => new(
        Guid.NewGuid(), SubjectType.Staff, false, true,
        [new ZoneGrant(Guid.NewGuid(), Guid.NewGuid(), FixedRoles.AccountantCode, FixedRoles.Accountant.Name, FixedRoles.Accountant.GrantedPermissions)]);

    private static AccountAccess ZoneManager() => new(
        Guid.NewGuid(), SubjectType.Staff, false, true,
        [new ZoneGrant(Guid.NewGuid(), Guid.NewGuid(), FixedRoles.ZoneManagerCode, FixedRoles.ZoneManager.Name, FixedRoles.ZoneManager.GrantedPermissions)]);

    private static SavePurchaseReceiptRequest Receipt() => new(Guid.NewGuid(), new DateOnly(2026, 11, 1), null, null, ReceivedAt: Chosen, ReceivedById: Other);

    [Fact]
    public async Task The_Owner_keeps_the_person_and_the_time_of_the_request()
    {
        var request = Receipt();

        var read = await PolicyOf(ZoneAccessKit.Owner()).ForCallerAsync(request, default);

        Assert.Same(request, read);
        Assert.Equal((Chosen, Other), (read.ReceivedAt, read.ReceivedById));
    }

    [Theory]
    [InlineData("accountant")]
    [InlineData("zone manager")]
    public async Task Any_other_account_loses_the_person_and_the_time_of_the_request(string role)
    {
        var access = role == "accountant" ? Accountant() : ZoneManager();

        var read = await PolicyOf(access).ForCallerAsync(Receipt(), default);

        Assert.Null(read.ReceivedAt);
        Assert.Null(read.ReceivedById);
        Assert.Null(read.ReceiptDate);
    }

    [Fact]
    public async Task An_unknown_caller_is_not_the_Owner()
    {
        var policy = new DocumentStampPolicy(new ZoneAccessGuard(new FakeCurrentUser(null), null!), new FixedTimeProvider(Now));

        Assert.False(await policy.MayChooseAsync(default));
    }

    [Fact]
    public void A_new_receipt_without_a_stamp_is_received_now_and_an_edit_keeps_the_saved_time()
    {
        var stripped = Receipt().WithoutStamp(Now);
        var saved = new DateTimeOffset(2026, 11, 20, 9, 15, 0, TimeSpan.FromHours(7));

        Assert.Equal(Now, PurchaseReceiptService.ReceivedAt(stripped, Now, kept: null));
        Assert.Equal(saved, PurchaseReceiptService.ReceivedAt(stripped, Now, kept: saved));
    }

    [Fact]
    public void A_new_receipt_that_names_a_time_is_received_then()
    {
        Assert.Equal(Chosen, PurchaseReceiptService.ReceivedAt(Receipt(), Now, kept: null));
    }

    [Fact]
    public void A_supplier_payment_without_a_stamp_is_paid_by_the_caller_now_and_today()
    {
        var request = new RecordSupplierPaymentRequest(Guid.NewGuid(), SupplierPaymentKind.Payment, new DateOnly(2026, 11, 1), 100m, PaymentMethod.Cash, PaidAt: Chosen, PaidById: Other);

        var stripped = request.WithoutStamp(Now);

        Assert.Null(stripped.PaidAt);
        Assert.Null(stripped.PaidById);
        Assert.Equal(new DateOnly(2026, 11, 30), stripped.PaymentDate);
        Assert.Equal(Now, SupplierPaymentRules.PaidAt(stripped, Now));
        Assert.Empty(SupplierPaymentRules.InvalidFields(stripped, Now).Where(field => field is "Payment date" or "Paid at"));
    }

    [Fact]
    public void A_customer_payment_without_a_stamp_is_collected_by_the_caller_now_and_today()
    {
        var request = new RecordCustomerPaymentRequest(Guid.NewGuid(), new DateOnly(2026, 11, 1), 100m, CustomerPaymentMethod.Cash, CollectedByAccountId: Other, PaidAt: Chosen);

        var stripped = request.WithoutStamp(Now);

        Assert.Null(stripped.CollectedByAccountId);
        Assert.Null(stripped.PaidAt);
        Assert.Equal(Now, CustomerPaymentRules.PaidAt(stripped, Now));
        Assert.DoesNotContain("Payment date", CustomerPaymentRules.InvalidFields(stripped, Now));
    }

    [Fact]
    public void A_sales_order_without_a_stamp_has_no_taker_no_time_and_an_advance_collected_by_the_caller_now()
    {
        var advance = new SalesOrderAdvanceInput(100m, SalesOrderAdvanceMethod.Cash, CollectedById: Other, PaidAt: Chosen);
        var request = new SaveSalesOrderRequest(null, Guid.NewGuid(), false, null, SalesOrderSource.Phone, Other, Chosen, Chosen, null, 0m, false, [], advance);

        var stripped = request.WithoutStamp(Now);

        Assert.Null(stripped.ReceivedById);
        Assert.Null(stripped.OrderedAt);
        Assert.Equal(Chosen, stripped.PickupAt);
        Assert.Null(stripped.Advance!.CollectedById);
        Assert.Null(stripped.Advance.PaidAt);
        Assert.Equal(100m, stripped.Advance.Amount);
    }

    [Fact]
    public void A_cash_voucher_without_a_stamp_has_no_collector_and_the_time_now()
    {
        var request = new SaveCashVoucherRequest(null, CashDirection.Receipt, CashFund.Cash, null, Guid.NewGuid(), Chosen, 100m, CollectorId: Other);

        var stripped = request.WithoutStamp(Now);

        Assert.Null(stripped.CollectorId);
        Assert.Equal(Now, stripped.OccurredAt);
    }

    [Fact]
    public void A_wage_payment_without_a_stamp_is_paid_now_by_the_caller_and_an_edit_keeps_both()
    {
        var sheet = new PayPayrollRequest(Chosen, PaymentMethod.Cash, null, [], PaidById: Other).WithoutStamp(Now);
        var standalone = new StandalonePayrollPaymentRequest(Guid.NewGuid(), 100m, Chosen, PaymentMethod.Cash, null, PaidById: Other).WithoutStamp(Now);
        var edit = new UpdatePayrollPaymentRequest(Chosen, PaymentMethod.Cash, null, null, Other, "v").WithoutStamp(Now);

        Assert.Equal((Now, null), (sheet.PaidAt, sheet.PaidById));
        Assert.Equal((Now, null), (standalone.PaidAt, standalone.PaidById));
        Assert.Equal((null, null), (edit.PaidAt, edit.PaidById));
    }

    [Fact]
    public void An_outsider_payment_a_weighing_a_return_an_issue_and_a_disposal_lose_their_time_and_person()
    {
        Assert.Equal((null, null), WithPair(new PayOutsiderHireRequest(Chosen, PaymentMethod.Cash, PaidById: Other).WithoutStamp(Now)));
        Assert.Null(new WeighHarvestLotRequest("v", Chosen).WithoutStamp(Now).WeighedAt);
        Assert.Null(new SavePurchaseReturnRequest(null, Guid.NewGuid(), null, "x", ReturnedAt: Chosen).WithoutStamp(Now).ReturnedAt);
        Assert.Null(new CreatePurchaseReturnRequest("x", [], ReturnedAt: Chosen).WithoutStamp(Now).ReturnedAt);
        Assert.Null(new SaveInputIssueRequest(InputIssueKind.Use, null, Chosen, null, null, null, null, null, null, []).WithoutStamp(Now).IssuedAt);
        Assert.Null(new SaveProductDisposalRequest(null, Chosen, null, null, null, []).WithoutStamp(Now).DisposedAt);
        Assert.Null(new RecordCustomerDebtAdjustmentRequest(Guid.NewGuid(), 10m, "x", Chosen).WithoutStamp(Now).OccurredAt);

        static (DateTimeOffset?, Guid?) WithPair(PayOutsiderHireRequest request) => (request.PaidAt, request.PaidById);
    }
}
