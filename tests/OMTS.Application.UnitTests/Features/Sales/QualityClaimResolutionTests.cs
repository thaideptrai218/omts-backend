using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Common.Results;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Authorization.Models;
using OMTS.Application.Features.Sales.Payments;
using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Application.Features.Sales.Refunds;
using OMTS.Application.UnitTests.Fakes;
using OMTS.Domain.Common;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.CashBook;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.UnitTests.Features.Sales;

/// <summary>
/// A quality claim moves from Accepted to Resolved when its return or price adjustment is saved and back to Accepted when that is cancelled; the money paid back with a voucher is saved with it and
/// cancelled with it, so cancelling a return or an adjustment reverses everything it did.
/// </summary>
public class QualityClaimResolutionTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 3, 0, 0, TimeSpan.Zero);
    private static readonly Guid Me = Guid.NewGuid();

    private sealed class AnyStatusCatalog : IStatusCatalog
    {
        public string CodeOf(int statusId) => $"S{statusId}";

        public string DisplayNameOf(int statusId) => $"Status {statusId}";
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public List<AuditableEntity> Changed { get; } = [];

        public Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task ReloadAsync(object entity, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public void DiscardChanges()
        {
        }

        public void ExpectRowVersion(AuditableEntity entity, byte[] rowVersion)
        {
        }

        public void MarkChanged(AuditableEntity entity) => Changed.Add(entity);
    }

    private sealed class FakeClaims(params QualityClaim[] claims) : IQualityClaimRepository
    {
        public void Add(QualityClaim claim) => throw new NotSupportedException();

        public Task<bool> HasAwaitingAsync(Guid invoiceId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void AddRound(QualityClaimRound round) => throw new NotSupportedException();

        public Task<QualityClaim?> GetAwaitingForUpdateAsync(Guid invoiceId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<QualityClaim?> GetForEditAsync(Guid claimId, CancellationToken cancellationToken) => Task.FromResult(claims.FirstOrDefault(c => c.Id == claimId));

        public Task<IReadOnlyList<QualityClaim>> ListOfInvoiceAsync(Guid invoiceId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<QualityClaim?> GetDetailAsync(Guid claimId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<(IReadOnlyList<QualityClaim> Items, int Total)> SearchAsync(PermittedZones zones, int? statusId, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<QualityClaim> Items, int Total)> ListOfCustomerAsync(Guid customerId, int page, int pageSize, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<QualityClaimCounts> CountsAsync(PermittedZones zones, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<QualityClaimResolutionRow?> GetResolutionAsync(Guid claimId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<QualityClaimSending>> ListSendingsAsync(Guid claimId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakePayments : ICustomerPaymentRepository
    {
        public List<CustomerPayment> Items { get; } = [];

        public void Add(CustomerPayment payment) => Items.Add(payment);

        public Task<Guid?> FindIdByCodeAsync(string code, Guid? exceptPaymentId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.Where(p => p.Code == code && p.Id != exceptPaymentId).Select(p => (Guid?)p.Id).FirstOrDefault());

        public Task<CustomerPayment?> GetRefundOfReturnForEditAsync(Guid salesReturnId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(p => p.SalesReturnId == salesReturnId && p.StatusId != StatusIds.CustomerPayment.Cancelled));

        public Task<CustomerPayment?> GetRefundOfAdjustmentForEditAsync(Guid priceAdjustmentId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.FirstOrDefault(p => p.SalesPriceAdjustmentId == priceAdjustmentId && p.StatusId != StatusIds.CustomerPayment.Cancelled));

        public void RemoveAllocation(CustomerPaymentAllocation allocation) => throw new NotSupportedException();

        public void AddAllocation(CustomerPaymentAllocation allocation) => throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerPayment>> GetPendingTransfersAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomerPayment?> GetForEditAsync(Guid paymentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerPayment>> GetForEditAsync(IReadOnlyCollection<Guid> paymentIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomerPayment?> GetAsync(Guid paymentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomerPayment?> FindByDeduplicationKeyAsync(string key, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomerPayment?> FindNotCancelledByBankReferenceAsync(string bankReference, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CustomerPayment?> FindRecordedTransferAsync(string bankReference, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CustomerPayment>> WithoutInvoiceForEditAsync(string invoiceCode, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, decimal>> ReceivedWithoutInvoiceAsync(IReadOnlyCollection<string> invoiceCodes, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<CustomerPayment> Items, int Total, decimal TotalAmount)> AwaitingConfirmationAsync(int page, int pageSize, DateTimeOffset? paidBefore, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AwaitingCashSummary> AwaitingCashOfAsync(Guid collectorAccountId, DateTimeOffset overdueBefore, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RefundVoucherRef?> GetRefundVoucherOfReturnAsync(Guid salesReturnId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<RefundVoucherRef?> GetRefundVoucherOfAdjustmentAsync(Guid priceAdjustmentId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> HasMoneyPaidBackAsync(Guid paymentId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class FakeCashAccounts(params CashAccount[] accounts) : ICashAccountRepository
    {
        public Task<CashAccount?> GetForEditAsync(Guid accountId, CancellationToken cancellationToken) => Task.FromResult(accounts.FirstOrDefault(a => a.Id == accountId));

        public Task<IReadOnlyDictionary<Guid, CashAccount>> GetByIdsAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<CashAccount>> ListAsync(CashAccountKind? kind, bool includeInactive, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<CashAccount?> FindDuplicateAsync(CashAccountKind kind, string providerName, string accountNumber, Guid? exceptAccountId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<CashAccount?> FindBankAccountAsync(string bankBin, string accountNumber, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> IsUsedAsync(Guid accountId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public void Add(CashAccount account) => throw new NotSupportedException();

        public void Remove(CashAccount account) => throw new NotSupportedException();
    }

    private sealed class FakeNumbers : IDocumentNumberAllocator
    {
        private long last;

        public Task<long> NextAsync(string key, CancellationToken cancellationToken) => Task.FromResult(++last);
    }

    private sealed class Setup
    {
        public Setup(QualityClaim[]? claims = null, CashAccount[]? accounts = null)
        {
            var user = new FakeCurrentUser(Me);
            var time = new FixedTimeProvider(Now);
            var catalog = new AnyStatusCatalog();
            Audit = new FakeAuditEventRepository();
            var audit = new AuditLogService(Audit, user, catalog, time);
            UnitOfWork = new FakeUnitOfWork();
            Payments = new FakePayments();
            Resolutions = new QualityClaimResolutions(new FakeClaims(claims ?? []), catalog, audit, UnitOfWork);
            Vouchers = new SalesRefundVouchers(
                Payments, new FakeCashAccounts(accounts ?? []), new CustomerPaymentCodeService(Payments, new FakeNumbers()), new CustomerPaymentStatusChanges(audit, catalog, user, time), audit, user, time);
        }

        public FakeAuditEventRepository Audit { get; }

        public FakeUnitOfWork UnitOfWork { get; }

        public FakePayments Payments { get; }

        public QualityClaimResolutions Resolutions { get; }

        public SalesRefundVouchers Vouchers { get; }
    }

    private static QualityClaim Claim(int statusId = StatusIds.QualityClaim.Accepted, QualityClaimOffer? offer = QualityClaimOffer.ReturnAllGoods, Guid? invoiceId = null, decimal? offerAmount = null) => new()
    {
        Code = "KN000001", InvoiceId = invoiceId ?? Guid.NewGuid(), StatusId = statusId, Offer = offer, OfferAmount = offerAmount,
    };

    // ---- claim status transitions

    [Theory]
    [InlineData(StatusIds.QualityClaim.Accepted, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.None)]
    [InlineData(StatusIds.QualityClaim.Accepted, QualityClaimOffer.PriceCutWholeInvoice, QualityClaimOffer.PriceCutWholeInvoice, QualityClaimResolutionRefusal.None)]
    // the offer the trader accepted is the one that is carried out
    [InlineData(StatusIds.QualityClaim.Accepted, QualityClaimOffer.PriceCutWholeInvoice, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.OtherOffer)]
    [InlineData(StatusIds.QualityClaim.Accepted, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.PriceCutWholeInvoice, QualityClaimResolutionRefusal.OtherOffer)]
    // only an accepted offer is carried out, and only once
    [InlineData(StatusIds.QualityClaim.Resolved, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.NotAccepted)]
    [InlineData(StatusIds.QualityClaim.OfferMade, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.NotAccepted)]
    [InlineData(StatusIds.QualityClaim.OfferDeclined, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.NotAccepted)]
    [InlineData(StatusIds.QualityClaim.AwaitingResponse, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.NotAccepted)]
    [InlineData(StatusIds.QualityClaim.Rejected, QualityClaimOffer.ReturnAllGoods, QualityClaimOffer.ReturnAllGoods, QualityClaimResolutionRefusal.NotAccepted)]
    public void A_claim_is_carried_out_only_by_the_offer_the_trader_accepted(int statusId, QualityClaimOffer offered, QualityClaimOffer carriedOutBy, QualityClaimResolutionRefusal expected)
    {
        var claim = Claim(statusId, offered);

        Assert.Equal(expected, QualityClaimResolutions.Refusal(claim, claim.InvoiceId, carriedOutBy));
    }

    [Fact]
    public void A_claim_of_another_invoice_is_refused()
    {
        var claim = Claim();

        Assert.Equal(QualityClaimResolutionRefusal.OtherInvoice, QualityClaimResolutions.Refusal(claim, Guid.NewGuid(), QualityClaimOffer.ReturnAllGoods));
        Assert.Equal(QualityClaimResolutionRefusal.None, QualityClaimResolutions.Refusal(claim, null, QualityClaimOffer.ReturnAllGoods));
    }

    [Fact]
    public async Task Loading_a_claim_answers_what_is_wrong_with_it()
    {
        var accepted = Claim();
        var resolved = Claim(StatusIds.QualityClaim.Resolved);
        var setup = new Setup([accepted, resolved]);

        var ok = await setup.Resolutions.LoadAsync(accepted.Id, accepted.InvoiceId, QualityClaimOffer.ReturnAllGoods, default);
        var unknown = await setup.Resolutions.LoadAsync(Guid.NewGuid(), null, QualityClaimOffer.ReturnAllGoods, default);
        var otherOffer = await setup.Resolutions.LoadAsync(accepted.Id, null, QualityClaimOffer.PriceCutWholeInvoice, default);
        var done = await setup.Resolutions.LoadAsync(resolved.Id, null, QualityClaimOffer.ReturnAllGoods, default);

        Assert.Same(accepted, ok.Value);
        Assert.Equal((ErrorKind.Validation, "Quality claim"), (unknown.Error!.Kind, unknown.Error.Details!["field"]));
        Assert.Equal((ErrorKind.Validation, "Quality claim"), (otherOffer.Error!.Kind, otherOffer.Error.Details!["field"]));
        Assert.Equal(ErrorKind.Conflict, done.Error!.Kind);
    }

    [Fact]
    public void Saving_the_return_or_the_adjustment_resolves_the_claim_and_audits_it()
    {
        var claim = Claim();
        var setup = new Setup();

        setup.Resolutions.Resolve(claim, nameof(SalesReturn), "TL000007");

        Assert.Equal(StatusIds.QualityClaim.Resolved, claim.StatusId);
        Assert.Contains(claim, setup.UnitOfWork.Changed);
        var audited = Assert.Single(setup.Audit.Added);
        Assert.Equal((QualityClaimResolutions.ResolvedAction, "KN000001"), (audited.Action, audited.RecordCode));
    }

    [Fact]
    public async Task Cancelling_the_return_or_the_adjustment_brings_a_resolved_claim_back_to_accepted()
    {
        var claim = Claim(StatusIds.QualityClaim.Resolved);
        var setup = new Setup([claim]);

        await setup.Resolutions.ReopenAsync(claim.Id, nameof(SalesPriceAdjustment), "GG000003", "Recorded by mistake", default);

        Assert.Equal(StatusIds.QualityClaim.Accepted, claim.StatusId);
        var audited = Assert.Single(setup.Audit.Added);
        Assert.Equal((QualityClaimResolutions.ReopenedAction, "Recorded by mistake"), (audited.Action, audited.Reason));
    }

    [Theory]
    [InlineData(StatusIds.QualityClaim.Accepted)]
    [InlineData(StatusIds.QualityClaim.OfferDeclined)]
    [InlineData(StatusIds.QualityClaim.Rejected)]
    public async Task A_claim_that_is_not_resolved_is_left_as_it_is(int statusId)
    {
        var claim = Claim(statusId);
        var setup = new Setup([claim]);

        await setup.Resolutions.ReopenAsync(claim.Id, nameof(SalesReturn), "TL000007", "Mistake", default);

        Assert.Equal(statusId, claim.StatusId);
        Assert.Empty(setup.Audit.Added);
    }

    // ---- the voucher of the refund

    [Fact]
    public async Task The_refund_is_a_completed_cash_book_payment_voucher_naming_its_return()
    {
        var setup = new Setup();
        var customer = new Customer { Name = "Anh Tùng" };
        var returnId = Guid.NewGuid();

        var voucher = await setup.Vouchers.StageAsync(customer, 700_000m, new SalesRefundInput(CustomerPaymentMethod.Cash), "TL000007", returnId, null, default);

        Assert.Same(voucher, Assert.Single(setup.Payments.Items));
        Assert.Equal((CustomerPaymentKind.PaidBack, 700_000m, CustomerPaymentMethod.Cash, StatusIds.CustomerPayment.Completed), (voucher!.Kind, voucher.Amount, voucher.Method, voucher.StatusId));
        Assert.Equal((customer.Id, returnId, (Guid?)null, "TL000007", Me), (voucher.CustomerId, voucher.SalesReturnId, voucher.SalesPriceAdjustmentId, voucher.Note, voucher.CollectedByAccountId));
        Assert.Equal((Now, new DateOnly(2026, 11, 30)), (voucher.ConfirmedAt, voucher.PaymentDate));
        Assert.StartsWith("PT", voucher.Code);
        Assert.Contains(setup.Audit.Added, e => e.Action == "CustomerPayment.Recorded" && e.RecordCode == voucher.Code);
    }

    [Fact]
    public async Task A_transfer_refund_keeps_its_bank_reference_and_its_bank_account()
    {
        var bank = new CashAccount { Kind = CashAccountKind.Bank, IsActive = true };
        var setup = new Setup(accounts: [bank]);

        var voucher = await setup.Vouchers.StageAsync(
            new Customer(), 250_000m, new SalesRefundInput(CustomerPaymentMethod.OtherTransfer, "  FT2611  ", bank.Id), "GG000003", null, Guid.NewGuid(), default);

        Assert.Equal((CustomerPaymentMethod.OtherTransfer, "FT2611", bank.Id), (voucher!.Method, voucher.BankReference, voucher.CashAccountId));
        Assert.NotNull(voucher.SalesPriceAdjustmentId);
    }

    [Fact]
    public async Task Nothing_is_paid_back_when_the_debt_takes_the_whole_value()
    {
        var setup = new Setup();

        var voucher = await setup.Vouchers.StageAsync(new Customer(), 0m, null, "TL000007", Guid.NewGuid(), null, default);

        Assert.Null(voucher);
        Assert.Empty(setup.Payments.Items);
        Assert.Empty(setup.Audit.Added);
    }

    [Fact]
    public async Task The_refund_input_is_read_only_when_something_is_paid_back()
    {
        var setup = new Setup();

        Assert.Empty(await setup.Vouchers.InvalidFieldsAsync(null, 0m, default));
        Assert.Equal(["Refund method"], await setup.Vouchers.InvalidFieldsAsync(null, 1m, default));
        Assert.Equal(["Refund method"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(null), 1m, default));
        Assert.Equal(["Refund method"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.VietQrInvoice), 1m, default));
        Assert.Equal(["Refund method"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.EWallet), 1m, default));
        Assert.Empty(await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.Cash), 1m, default));
        Assert.Empty(await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.OtherTransfer), 1m, default));
    }

    [Fact]
    public async Task A_transfer_names_an_active_bank_account_and_a_short_reference_and_cash_names_no_account()
    {
        var active = new CashAccount { Kind = CashAccountKind.Bank, IsActive = true };
        var inactive = new CashAccount { Kind = CashAccountKind.Bank, IsActive = false };
        var wallet = new CashAccount { Kind = CashAccountKind.EWallet, IsActive = true };
        var setup = new Setup(accounts: [active, inactive, wallet]);

        Assert.Empty(await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.OtherTransfer, "FT1", active.Id), 1m, default));
        Assert.Equal(["Refund cash account"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.OtherTransfer, null, inactive.Id), 1m, default));
        Assert.Equal(["Refund cash account"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.OtherTransfer, null, wallet.Id), 1m, default));
        Assert.Equal(["Refund cash account"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.OtherTransfer, null, Guid.NewGuid()), 1m, default));
        Assert.Equal(["Refund bank reference"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.OtherTransfer, new string('x', 101)), 1m, default));
        Assert.Equal(["Refund cash account"], await setup.Vouchers.InvalidFieldsAsync(new SalesRefundInput(CustomerPaymentMethod.Cash, null, active.Id), 1m, default));
    }

    // ---- the reversal

    [Fact]
    public async Task Cancelling_a_return_cancels_the_voucher_of_its_refund_with_the_reason()
    {
        var setup = new Setup();
        var returnId = Guid.NewGuid();
        var voucher = (await setup.Vouchers.StageAsync(new Customer(), 700_000m, new SalesRefundInput(CustomerPaymentMethod.Cash), "TL000007", returnId, null, default))!;

        var cancelled = await setup.Vouchers.CancelOfReturnAsync(returnId, "Recorded by mistake", default);

        Assert.Same(voucher, cancelled);
        Assert.Equal((StatusIds.CustomerPayment.Cancelled, "Recorded by mistake", Me, Now), (voucher.StatusId, voucher.CancelReason, voucher.CancelledByAccountId, voucher.CancelledAt));
        Assert.Contains(setup.Audit.Added, e => e.Action == CustomerPaymentStatusChanges.CancelledAction && e.RecordCode == voucher.Code);
        // It counts nowhere any more, so a second cancellation finds nothing to cancel.
        Assert.Null(await setup.Vouchers.CancelOfReturnAsync(returnId, "Again", default));
    }

    [Fact]
    public async Task Cancelling_an_adjustment_cancels_only_the_voucher_of_that_adjustment()
    {
        var setup = new Setup();
        var adjustmentId = Guid.NewGuid();
        var mine = (await setup.Vouchers.StageAsync(new Customer(), 100_000m, new SalesRefundInput(CustomerPaymentMethod.Cash), "GG000003", null, adjustmentId, default))!;
        var other = (await setup.Vouchers.StageAsync(new Customer(), 200_000m, new SalesRefundInput(CustomerPaymentMethod.Cash), "GG000004", null, Guid.NewGuid(), default))!;

        await setup.Vouchers.CancelOfAdjustmentAsync(adjustmentId, "Recorded by mistake", default);

        Assert.Equal((StatusIds.CustomerPayment.Cancelled, StatusIds.CustomerPayment.Completed), (mine.StatusId, other.StatusId));
    }

    [Fact]
    public async Task A_return_that_paid_nothing_back_has_no_voucher_to_cancel()
    {
        var setup = new Setup();

        Assert.Null(await setup.Vouchers.CancelOfReturnAsync(Guid.NewGuid(), "Mistake", default));
        Assert.Null(await setup.Vouchers.CancelOfAdjustmentAsync(Guid.NewGuid(), "Mistake", default));
        Assert.Empty(setup.Audit.Added);
    }
}
