using OMTS.Application.Common;
using OMTS.Application.Common.Interfaces;
using OMTS.Application.Common.Interfaces.Persistence;
using OMTS.Application.Features.Audit;
using OMTS.Application.Features.Audit.Models;
using OMTS.Application.Features.Harvest;
using OMTS.Application.Features.Sales.Orders;
using OMTS.Application.Features.Sales.Products;
using OMTS.Application.Features.Sales.QualityClaims;
using OMTS.Domain.Constants;
using OMTS.Domain.Entities.Identity;
using OMTS.Domain.Entities.Sales;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Invoices;

/// <summary>
/// SALE-05 step 8 (and SALE-05.6/05.8 instead of 7-8) in the caller's unit of work: the Completed invoice, its lines and the cash payment Awaiting confirmation, the close of each lot whose
/// "sold the whole lot" mark is kept, and their audit rows. The profile and the linked request are marked changed, so a parallel merge or cancel and this save cannot both win.
/// </summary>
public sealed class SalesInvoiceWriter(
    ISalesInvoiceRepository invoices,
    ICooperativeRepository cooperatives,
    SalesInvoiceLotSettler lotSettler,
    ProductStockLedger productLedger,
    SalesOrderProgress orderProgress,
    IPurchaseRequestRepository requests,
    IStatusCatalog statusCatalog,
    AuditLogService audit,
    IUnitOfWork unitOfWork,
    ICurrentUser currentUser,
    TimeProvider timeProvider)
{
    public const string RecordType = nameof(SalesInvoice);
    public const string PaymentRecordType = nameof(CustomerPayment);
    public const string CreatedAction = "SalesInvoice.Created";
    public const string PaymentRecordedAction = "CustomerPayment.Recorded";
    public const string CodeUnusedAction = "SalesInvoice.CodeUnused";
    public const string TransferTakenAction = "CustomerPayment.TakenByInvoice";

    /// <param name="sellerOnTransfer">
    /// Set when the bank notification saves a sale paid by VietQR (GFR-08): the Zone Manager who sold it, who is then the creator, the collector of the cash part and the actor
    /// of their audit rows. The sale was checked when its code was shown, so a lot closed meanwhile stays as it is instead of refusing money that has arrived.
    /// </param>
    internal async Task<SalesInvoice> WriteAsync(
        SalesInvoiceEntries entries, SalesInvoiceFacts facts, SalesInvoiceDecision decision, string code, string? paymentCode, string? deduplicationKey, CancellationToken cancellationToken,
        Guid? sellerOnTransfer = null)
    {
        var now = timeProvider.GetUtcNow();
        var today = BusinessClock.ToBusinessDate(now);
        var creator = sellerOnTransfer ?? currentUser.AccountId!.Value;
        var claimDays = (await cooperatives.GetCurrentAsync(cancellationToken))?.ClaimWindowDays ?? Cooperative.DefaultClaimWindowDays;
        var invoice = new SalesInvoice
        {
            Code = code,
            InvoicedAt = now,
            InvoiceDate = today,
            ClaimDeadline = QualityClaimWindow.LastDay(today, claimDays),
            ZoneId = facts.ZoneId,
            CustomerId = facts.Customer?.Id,
            Customer = facts.Customer,
            PurchaseRequestId = facts.Request?.Id,
            SalesOrderId = facts.Order?.Order.Id,
            Note = entries.Note,
            TakesRequestInFull = entries.TakesRequestInFull,
            DiscountAmount = entries.Discount,
            DiscountDecidedByOwner = entries.Discount > 0m,
            OtherCharges = entries.OtherCharges,
            Subtotal = decision.Subtotal,
            VatTotal = decision.VatTotal,
            Total = decision.Total,
            PaymentTerm = decision.Term,
            CreatedByAccountId = creator,
            DeduplicationKey = deduplicationKey,
        };
        foreach (var line in decision.Lines)
        {
            var invoiceLine = new SalesInvoiceLine
            {
                LineNumber = line.Entry.LineNumber,
                ProductId = line.Product.Id,
                Product = line.Product,
                HarvestLotId = line.Lot.Id,
                HarvestLot = line.Lot,
                WeighingSheetId = line.Entry.SheetId,
                SalesOrderLineId = line.Resolved.OrderLine?.Id,
                UnitId = line.Resolved.Unit.UnitId,
                UnitCode = line.Resolved.Unit.Code,
                UnitName = line.Resolved.Unit.Name,
                Factor = line.Resolved.Unit.Factor,
                Quantity = line.Resolved.Quantity,
                Kg = line.Entry.Kg,
                UnitPrice = line.UnitPrice,
                ListPrice = line.ListPrice,
                PriceSource = line.PriceSource,
                Amount = line.Amount,
                VatAmount = line.VatAmount,
            };
            line.Vat.ApplyTo(invoiceLine);
            invoice.Lines.Add(invoiceLine);
        }

        invoices.Add(invoice);
        // The kg of every line leave the stock of their product on their lot, in the same save as the invoice. A correction or cancellation of the invoice undoes them with
        // ProductStockLedger.ReverseAsync(invoice.Id).
        productLedger.PostSale(invoice, facts.Customer);
        MarkReferencesChanged(facts);
        var orderMoves = facts.Order is { } orderFacts ? WriteOrderLink(invoice, orderFacts, decision.AdvanceUse, sellerOnTransfer is not null) : null;
        await OrderRequestAsync(facts.Order?.Order.PurchaseRequestId, cancellationToken);
        audit.Record(new AuditEntry(CreatedAction, RecordType)
        {
            RecordId = invoice.Id,
            RecordCode = invoice.Code,
            ZoneId = invoice.ZoneId,
            After = Snapshot(invoice, entries, facts, decision.AdvanceUse, orderMoves),
            ActorAccountId = sellerOnTransfer,
        });

        if (paymentCode is not null)
        {
            RecordCash(invoice, decision.Cash.Recorded, paymentCode, today, creator, sellerOnTransfer);
        }

        foreach (var transfer in facts.ReceivedTransfers ?? [])
        {
            TakeTransfer(invoice, transfer, now);
        }

        // The status of a lot follows its kg only (owner decision of 02/12/2026): a lot this invoice leaves with no kg is sold out and closes; the line marks are set there too.
        await lotSettler.SettleAsync(invoice, new Dictionary<Guid, decimal>(), cancellationToken);
        return invoice;
    }

    /// <summary>
    /// BR-SALE-08: the codes an attempt took (outside the save, <see cref="IDocumentNumberAllocator"/>) and no invoice holds, with why, so the audit log explains the gap they leave.
    /// Added to the caller's unit of work, which must hold nothing else.
    /// </summary>
    internal void RecordUnusedCodes(string code, string? paymentCode, Guid? zoneId, string reason) =>
        audit.Record(new AuditEntry(CodeUnusedAction, RecordType)
        {
            RecordCode = code,
            ZoneId = zoneId,
            After = new { InvoiceCode = code, PaymentCode = paymentCode },
            Reason = reason,
        });

    /// <summary>
    /// "Chuyển khoản": a transfer that arrived with the invoice code before the invoice existed (it waited without a customer) becomes a Completed payment of the invoice, as if it had arrived after
    /// (BankTransferNoticeService pays an existing invoice the same way). It is marked changed, so the Accountant settling it at this moment and this save cannot both win.
    /// </summary>
    private void TakeTransfer(SalesInvoice invoice, CustomerPayment transfer, DateTimeOffset now)
    {
        var before = statusCatalog.CodeOf(transfer.StatusId);
        transfer.InvoiceId = invoice.Id;
        transfer.Invoice = invoice;
        transfer.CustomerId = invoice.CustomerId;
        transfer.TransferInvoiceCode = null;
        transfer.StatusId = StatusIds.CustomerPayment.Completed;
        transfer.ConfirmedAt = now;
        unitOfWork.MarkChanged(transfer);
        invoice.Payments.Add(transfer);
        audit.Record(new AuditEntry(TransferTakenAction, PaymentRecordType)
        {
            RecordId = transfer.Id,
            RecordCode = transfer.Code,
            Before = new { Status = before },
            After = new { Status = statusCatalog.CodeOf(transfer.StatusId), InvoiceCode = invoice.Code, transfer.CustomerId, transfer.Amount, transfer.BankReference },
        });
    }

    private void RecordCash(SalesInvoice invoice, decimal amount, string code, DateOnly today, Guid collector, Guid? actor)
    {
        var payment = new CustomerPayment
        {
            Code = code,
            CustomerId = invoice.CustomerId,
            Kind = CustomerPaymentKind.Payment,
            PaymentDate = today,
            PaidAt = invoice.InvoicedAt,
            Amount = amount,
            Method = CustomerPaymentMethod.Cash,
            InvoiceId = invoice.Id,
            Invoice = invoice,
            CollectedByAccountId = collector,
            RecordedByAccountId = collector,
        };
        invoices.AddPayment(payment);
        invoice.Payments.Add(payment);
        audit.Record(new AuditEntry(PaymentRecordedAction, PaymentRecordType)
        {
            RecordId = payment.Id,
            RecordCode = payment.Code,
            After = new
            {
                payment.Kind, payment.Method, payment.Amount, payment.PaymentDate, payment.CustomerId, InvoiceCode = invoice.Code, payment.CollectedByAccountId,
                Status = statusCatalog.CodeOf(payment.StatusId),
            },
            ActorAccountId = actor,
        });
    }

    /// <summary>
    /// The invoice of an order, in the same save: the reserved advance of the order is set against it (oldest advance first, each part a <see cref="CustomerPaymentAllocation"/>), and the order is Completed:
    /// an order has one invoice, so making it ends the order. The order is marked changed, so a parallel invoice, finish or cancel of the same order makes one of the two saves fail.
    /// An order that was ended while the transfer of the invoice was awaited keeps its status: the money has arrived, so the invoice is saved and the audit log says so.
    /// </summary>
    private string? WriteOrderLink(SalesInvoice invoice, SalesInvoiceOrderFacts facts, decimal advanceUse, bool savedOnTransfer)
    {
        var order = facts.Order;
        if (advanceUse > 0m)
        {
            var plan = SalesInvoiceOrderShare.AdvancePlan(facts.Advances.Select(a => new AdvanceLeft(a.Id, SalesOrderViews.Left(a))), advanceUse);
            foreach (var use in plan)
            {
                invoices.AddAllocation(new CustomerPaymentAllocation { PaymentId = use.PaymentId, InvoiceId = invoice.Id, Amount = use.Amount });
                // Read for what is left of it, so a parallel invoice of the order that takes the same money and this save cannot both win.
                unitOfWork.MarkChanged(facts.Advances.First(a => a.Id == use.PaymentId));
            }
        }

        unitOfWork.MarkChanged(order);
        var wasOpen = SalesOrderRules.IsOpen(order.StatusId);
        var from = statusCatalog.CodeOf(order.StatusId);
        orderProgress.OnInvoiceSaved(order);
        return savedOnTransfer && !wasOpen ? $"The order was {from} when the transfer arrived." : null;
    }

    // A request still open is Ordered once its order is invoiced; marked changed, so a parallel answer or cancel of it and this save cannot both win.
    private async Task OrderRequestAsync(Guid? requestId, CancellationToken cancellationToken)
    {
        if (requestId is { } id && await requests.GetForEditAsync(id, cancellationToken) is { } request && SalesOrderRules.InvoiceOrdersRequest(request.StatusId))
        {
            var from = request.StatusId;
            request.StatusId = StatusIds.PurchaseRequest.Ordered;
            unitOfWork.MarkChanged(request);
            audit.RecordStatusChange(nameof(PurchaseRequest), request.Id, request.Code, from, StatusIds.PurchaseRequest.Ordered);
        }
    }

    private void MarkReferencesChanged(SalesInvoiceFacts facts)
    {
        // CustomerReferences: a merge at this moment conflicts, so no invoice stays on a merged profile; a trader's cancel of the request conflicts too.
        if (facts.Customer is { } customer)
        {
            unitOfWork.MarkChanged(customer);
        }

        if (facts.Request is { } request)
        {
            unitOfWork.MarkChanged(request);
        }
    }

    private object Snapshot(SalesInvoice invoice, SalesInvoiceEntries entries, SalesInvoiceFacts facts, decimal advanceUse, string? orderNote) => new
    {
        invoice.Code,
        invoice.SalesOrderId,
        OrderCode = facts.Order?.Order.Code,
        AdvanceUse = advanceUse,
        OrderNote = orderNote,
        invoice.Note,
        invoice.InvoiceDate,
        invoice.ZoneId,
        invoice.CustomerId,
        WalkInCustomer = invoice.CustomerId is null,
        invoice.PurchaseRequestId,
        invoice.TakesRequestInFull,
        Lines = invoice.Lines.Select(l => new { l.LineNumber, l.ProductId, ProductName = l.Product.Name, l.HarvestLotId, LotCode = l.HarvestLot.LotCode, l.WeighingSheetId, l.SalesOrderLineId, l.UnitId, l.UnitCode, l.Quantity, l.Kg, l.UnitPrice, l.ListPrice, l.PriceSource, l.Amount, l.SoldWholeLot }),
        invoice.Subtotal,
        Discount = invoice.DiscountAmount,
        invoice.DiscountDecidedByOwner,
        invoice.OtherCharges,
        invoice.Total,
        invoice.PaymentTerm,
        // The Owner's agreements confirmed at the port, kept as GBR-02 asks: "in person" approvals are not otherwise recorded.
        PayLaterAgreedBy = invoice.PaymentTerm != SalesPaymentTerm.PayLater ? null : facts.Request?.PayLaterAgreed == true ? "PurchaseRequest" : facts.ByOwner ? "Owner" : "OwnerOutsideOmts",
        SubtractedFromDebt = entries.SubtractExtraFromDebt,
        Status = statusCatalog.CodeOf(invoice.StatusId),
    };
}
