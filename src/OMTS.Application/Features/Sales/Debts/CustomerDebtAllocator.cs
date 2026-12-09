using OMTS.Application.Features.WaterQuality.Dtos;
using OMTS.Domain.Constants;
using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Debts;

/// <summary>A price cut of an invoice (BR-SALE-10 (3)), kept apart on the statement.</summary>
public sealed record CustomerLedgerPriceCut(Guid Id, DateOnly CutDate, decimal Amount, string Reason);

/// <summary>A sales invoice of a customer profile, cancelled ones included (the statement lists them; the debt and the allocation skip them).</summary>
/// <param name="Total">The total at its latest values (BR-SALE-10), the price cuts already taken off.</param>
/// <param name="CancelledAt">When SALE-08 cancelled it, shown in the statement (BR-DEBT-04).</param>
/// <param name="CancelReason">Why it was cancelled.</param>
/// <param name="PriceCuts">The price cuts that made <paramref name="Total"/> lower than what the invoice was saved with; the statement shows each as its own entry.</param>
/// <param name="ReturnValue">The value of its sales return that is not cancelled, 0 when it has none: the return covers the invoice in full (BR-DEBT-05 (1)).</param>
/// <param name="SalesOrderId">The order the invoice was made from: the only invoices an advance reserved for that order may cover (see <see cref="CustomerDebtAllocator"/>). Null for an invoice with no order.</param>
public sealed record CustomerLedgerInvoice(
    Guid CustomerId, Guid Id, string Code, DateTimeOffset InvoicedAt, DateOnly InvoiceDate, decimal Total, bool Cancelled, IReadOnlyList<CustomerLedgerPriceCut>? PriceCuts = null,
    DateTimeOffset? CancelledAt = null, string? CancelReason = null, decimal ReturnValue = 0m, Guid? SalesOrderId = null)
{
    /// <summary>What the invoice was worth before its price cuts.</summary>
    public decimal OriginalTotal => Total + (PriceCuts?.Sum(c => c.Amount) ?? 0m);
}

/// <summary>A sales return of an invoice of the profile, cancelled ones included (the statement lists them; the debt counts only those that stand).</summary>
/// <param name="At">When the return was recorded: the statement orders the entries of a day by time.</param>
/// <param name="Reason">The reason given for the return; the statement shows it as the note.</param>
public sealed record CustomerLedgerReturn(
    Guid CustomerId, Guid Id, string Code, Guid InvoiceId, string InvoiceCode, DateOnly ReturnDate, decimal Value, bool Cancelled, DateTimeOffset? CancelledAt, string? CancelReason, DateTimeOffset? At = null, string? Reason = null);

/// <summary>The part of a payment set against one invoice.</summary>
public sealed record CustomerLedgerAllocation(Guid InvoiceId, decimal Amount);

/// <summary>A debt adjustment of a profile (above 0 the customer owes more), cancelled ones included.</summary>
public sealed record CustomerLedgerAdjustment(
    Guid CustomerId, Guid Id, string Code, DateOnly AdjustmentDate, DateTimeOffset OccurredAt, decimal Amount, string Reason, bool Cancelled, DateTimeOffset? CancelledAt = null,
    AccountRef? RecordedBy = null);

/// <summary>A customer payment or money paid back of a profile, cancelled ones included.</summary>
/// <param name="InvoiceId">The invoice the money came with (cash at the port, VietQR code of the invoice): it covers that invoice first.</param>
/// <param name="InvoiceCode">The code of that invoice, for the statement.</param>
/// <param name="CancelledAt">When it was cancelled (DEBT-02.4), shown in the statement (BR-DEBT-04).</param>
/// <param name="Internals">The staff-only data of the statement of DEBT-03 (BR-DEBT-04); null where it is not read (debt list, allocation).</param>
/// <param name="PaidAt">When the money moved; the statement orders the entries of a day by it.</param>
/// <param name="DiscountAmount">Debt written off with the payment: it lowers the debt like money received does.</param>
/// <param name="Allocations">The invoices the payment names; what it does not name covers the oldest invoices.</param>
/// <param name="SalesOrderId">The order the payment is an advance on, with its code for the screens.</param>
/// <param name="OrderHoldsAdvance">True while that order is Draft or Delivering: the payment is then reserved for the order (see <see cref="CustomerDebtAllocator"/>).</param>
public sealed record CustomerLedgerPayment(
    Guid CustomerId, Guid Id, string Code, CustomerPaymentKind Kind, DateOnly PaymentDate, decimal Amount, CustomerPaymentMethod Method,
    Guid? InvoiceId, string? InvoiceCode, int StatusId, DateTimeOffset? CancelledAt = null, CustomerPaymentInternals? Internals = null,
    DateTimeOffset? PaidAt = null, decimal DiscountAmount = 0m, IReadOnlyList<CustomerLedgerAllocation>? Allocations = null,
    Guid? SalesOrderId = null, string? SalesOrderCode = null, bool OrderHoldsAdvance = false)
{
    public bool Cancelled => StatusId == StatusIds.CustomerPayment.Cancelled;

    public bool AwaitingConfirmation => StatusId == StatusIds.CustomerPayment.AwaitingConfirmation;

    /// <summary>A payment waiting for its bank transfer: it counts nowhere.</summary>
    public bool Pending => StatusId == StatusIds.CustomerPayment.PendingTransfer;

    /// <summary>It lowers (or, paid back, raises) the debt: not cancelled and not still waiting for its transfer.</summary>
    public bool Counts => !Cancelled && !Pending;

    /// <summary>An advance that counts and is still held by an open order: it lowers the debt but covers no invoice except the order's own.</summary>
    public bool Reserved => Counts && Kind == CustomerPaymentKind.Payment && OrderHoldsAdvance && SalesOrderId is not null;
}


/// <summary>
/// BR-DEBT-04: the internal data of a payment that the staff statement (DEBT-03) shows and the trader's statement (DEBT-04) leaves out: who recorded and who confirmed it,
/// the person who collected the money, its note and its cancel reason. A null person: the system did it, or nobody yet.
/// </summary>
public sealed record CustomerPaymentInternals(AccountRef? RecordedBy, AccountRef? ConfirmedBy, AccountRef? CollectedBy, string? Note, string? CancelReason);

/// <summary>An invoice not yet fully covered (BR-DEBT-05).</summary>
/// <param name="Covered">What the payments cover of its total.</param>
/// <param name="Unpaid">Total − covered, above 0.</param>
/// <param name="AgeDays">Days since its invoice date.</param>
public sealed record UnpaidInvoice(Guid Id, string Code, DateOnly InvoiceDate, decimal Total, decimal Covered, decimal Unpaid, int AgeDays);

/// <summary>The part of one payment that covers one invoice (the parts it names, the money taken with the invoice, or its share of the pool that pays the oldest invoices first).</summary>
public sealed record InvoiceCoverage(
    Guid InvoiceId, Guid PaymentId, string PaymentCode, CustomerPaymentMethod Method, DateOnly PaymentDate, DateTimeOffset? PaidAt, int StatusId, decimal Amount);

/// <summary>What is left of the advances paid on one open order: money the customer paid that is reserved for that order's own invoices.</summary>
public sealed record ReservedOrderAdvance(Guid SalesOrderId, string SalesOrderCode, decimal Amount);

/// <summary>The debt of one profile now and the invoices still unpaid, oldest first.</summary>
/// <param name="Debt">BR-DEBT-02 over the same rows; below 0 it is money owed back. It counts the reserved advances as paid, so the unpaid invoices add up to <see cref="DebtApartFromReserved"/>, not to it.</param>
/// <param name="OldestUnpaidDate">The date the age of the debt counts from; null when there is no debt apart from the reserved advances.</param>
/// <param name="Reserved">Per open order, what is left of its advances: shown apart ("Tiền ứng của DH…"), covering no invoice until that order's own invoices do.</param>
public sealed record CustomerDebtAllocation(
    decimal Debt, IReadOnlyList<UnpaidInvoice> UnpaidInvoices, DateOnly? OldestUnpaidDate, int? DebtAgeDays, IReadOnlyList<ReservedOrderAdvance>? Reserved = null,
    IReadOnlyList<InvoiceCoverage>? Coverage = null)
{
    /// <summary>The payments that cover each invoice and how much of it each covers, from <see cref="CustomerDebtAllocator.Allocate"/>; empty where the allocation is read from the database.</summary>
    public IReadOnlyList<InvoiceCoverage> InvoiceCoverage => Coverage ?? [];

    public static readonly CustomerDebtAllocation None = new(0m, [], null, null);

    /// <summary>The advances reserved for open orders, one entry per order.</summary>
    public IReadOnlyList<ReservedOrderAdvance> ReservedAdvances => Reserved ?? [];

    public decimal ReservedTotal => ReservedAdvances.Sum(r => r.Amount);

    /// <summary>
    /// The debt as it would be without the reserved advances: what the customer owes on invoices (above 0), or the credit that is really free (below 0). The unpaid invoices add up to it when it is above 0, and the
    /// limits of a payment (above the debt, money paid back) are read from it, so reserved money is never paid back or counted as free credit.
    /// </summary>
    public decimal DebtApartFromReserved => Debt + ReservedTotal;

    /// <summary>What is still unpaid of the invoice: 0 when it is covered, cancelled or of another profile.</summary>
    public decimal UnpaidOf(Guid invoiceId) => UnpaidInvoices.FirstOrDefault(i => i.Id == invoiceId)?.Unpaid ?? 0m;
}

/// <summary>
/// BR-DEBT-05 – which invoices of a customer profile are still unpaid, as a pure function of its rows, so every screen (DEBT-01, DEBT-03, MSG-SALE-15) gives one answer.
/// The debt stays one running total (BR-DEBT-02); this only shows how the money received covers the invoices:
/// (1) each invoice that is not cancelled needs its total at its latest values, less the sales return that covers it in full (CLAIM-03);
/// (2) the parts of a payment set against an invoice cover that invoice first (at most what it needs), and so does a payment that came with an invoice and names no part
/// (cash at the port, VietQR code of the invoice); what they do not cover goes to the pool;
/// (3) the rest of every payment, and its discount, goes to the pool; (4) money paid back and an adjustment that raises the debt are taken from the pool;
/// (5) the pool covers the oldest invoices first (invoice time, then code); a pool below 0 (a payment cancelled after money was paid back) makes the newest covered
/// invoices unpaid again for the difference. Cancelled invoices, payments and adjustments count nowhere, and neither does a payment still waiting for its transfer.
/// A merged profile's rows are re-pointed to the kept one (SALE-04.3), so they are allocated together. The unpaid amounts add up to the debt apart from the reserved advances
/// (<see cref="CustomerDebtAllocation.DebtApartFromReserved"/>) when it is above 0; when it is 0 or below no invoice is unpaid. A payment recorded before the parts existed names none, so it reads as before:
/// the oldest invoices first.
/// An advance on an order that is still Draft or Delivering is reserved for that order (<see cref="CustomerLedgerPayment.Reserved"/>): it still lowers the debt (the customer has paid), but it never goes to the pool,
/// so no oldest-first or other automatic allocation reaches it, and only its parts set against invoices of that same order cover anything. What is left of it is listed apart (<see cref="CustomerDebtAllocation.Reserved"/>).
/// When the order is Completed or Cancelled it is a plain payment again: its parts stand and the rest goes to the pool as general credit.
/// Seam for the invoices made from an order: the invoice row carries its order (<see cref="CustomerLedgerInvoice.SalesOrderId"/>) and saving the invoice writes parts of the order's advances against it; they are
/// honoured here, and nowhere else can a reserved advance reach an invoice.
/// </summary>
public static class CustomerDebtAllocator
{
    public static CustomerDebtAllocation Allocate(
        IEnumerable<CustomerLedgerInvoice> invoices, IEnumerable<CustomerLedgerPayment> payments, DateOnly today, IEnumerable<CustomerLedgerAdjustment>? adjustments = null)
    {
        var open = invoices.Where(i => !i.Cancelled).OrderBy(i => i.InvoicedAt).ThenBy(i => i.Code, StringComparer.Ordinal).ToList();
        var counted = payments.Where(p => p.Counts).OrderBy(p => p.PaymentDate).ThenBy(p => p.PaidAt).ThenBy(p => p.Code, StringComparer.Ordinal).ToList();
        var standing = (adjustments ?? []).Where(a => !a.Cancelled).ToList();
        var covered = open.ToDictionary(i => i.Id, _ => 0m);
        var needs = open.ToDictionary(i => i.Id, i => Math.Max(0m, i.Total - i.ReturnValue));

        var pool = new Pool();
        var coverage = new List<InvoiceCoverage>();
        var reserved = new Dictionary<Guid, (string Code, decimal Amount)>();
        var orderOf = open.Where(i => i.SalesOrderId is not null).ToDictionary(i => i.Id, i => i.SalesOrderId!.Value);
        foreach (var payment in counted)
        {
            if (payment.Kind == CustomerPaymentKind.PaidBack)
            {
                pool.Take(payment.Amount);
                continue;
            }

            var credit = payment.Amount + payment.DiscountAmount;
            if (payment.Reserved)
            {
                // Held for its order: only parts set against that order's own invoices cover anything; the rest stays reserved and never reaches the pool.
                var orderId = payment.SalesOrderId!.Value;
                var used = 0m;
                foreach (var part in payment.Allocations ?? [])
                {
                    if (needs.TryGetValue(part.InvoiceId, out var need) && orderOf.TryGetValue(part.InvoiceId, out var invoiceOrder) && invoiceOrder == orderId)
                    {
                        var own = Math.Min(part.Amount, need - covered[part.InvoiceId]);
                        covered[part.InvoiceId] += own;
                        used += own;
                        Cover(coverage, part.InvoiceId, payment, own);
                    }
                }

                if (credit - used > 0)
                {
                    reserved[orderId] = (payment.SalesOrderCode ?? string.Empty, reserved.GetValueOrDefault(orderId).Amount + credit - used);
                }

                continue;
            }

            var taken = 0m;
            if (payment.Allocations is { Count: > 0 } parts)
            {
                foreach (var part in parts)
                {
                    if (needs.TryGetValue(part.InvoiceId, out var need))
                    {
                        var own = Math.Min(part.Amount, need - covered[part.InvoiceId]);
                        covered[part.InvoiceId] += own;
                        taken += own;
                        Cover(coverage, part.InvoiceId, payment, own);
                    }
                }
            }
            else if (payment.InvoiceId is { } invoiceId && needs.TryGetValue(invoiceId, out var need))
            {
                var own = Math.Min(credit, need - covered[invoiceId]);
                covered[invoiceId] += own;
                taken += own;
                Cover(coverage, invoiceId, payment, own);
            }

            pool.Add(payment, credit - taken);
        }

        var adjusted = standing.Sum(a => a.Amount);
        if (adjusted >= 0)
        {
            pool.Take(adjusted);
        }
        else
        {
            pool.Add(null, -adjusted);
        }

        if (pool.Balance >= 0)
        {
            foreach (var invoice in open)
            {
                foreach (var (payment, amount) in pool.Spend(needs[invoice.Id] - covered[invoice.Id]))
                {
                    covered[invoice.Id] += amount;
                    if (payment is not null)
                    {
                        Cover(coverage, invoice.Id, payment, amount);
                    }
                }
            }
        }
        else
        {
            var shortfall = -pool.Balance;
            for (var i = open.Count - 1; i >= 0 && shortfall > 0; i--)
            {
                var part = Math.Min(shortfall, covered[open[i].Id]);
                covered[open[i].Id] -= part;
                shortfall -= part;
                Uncover(coverage, open[i].Id, part);
            }
        }

        var debt = CustomerDebtMath.Debt(new CustomerDebtFigures(
            open.Sum(i => i.Total),
            open.Sum(i => i.ReturnValue),
            counted.Where(p => p.Kind == CustomerPaymentKind.Payment).Sum(p => p.Amount),
            counted.Where(p => p.Kind == CustomerPaymentKind.PaidBack).Sum(p => p.Amount),
            counted.Where(p => p.Kind == CustomerPaymentKind.Payment).Sum(p => p.DiscountAmount),
            standing.Sum(a => a.Amount)));
        var unpaid = open
            .Where(i => needs[i.Id] > covered[i.Id])
            .Select(i => new UnpaidInvoice(i.Id, i.Code, i.InvoiceDate, i.Total, i.Total - needs[i.Id] + covered[i.Id], needs[i.Id] - covered[i.Id], today.DayNumber - i.InvoiceDate.DayNumber))
            .ToList();
        // A debt with no unpaid invoice comes only from money paid back above the payments, or an adjustment (no invoice left to explain it): it is as old as that entry.
        // The age is read apart from the reserved advances: they are set aside for their orders and pay none of the unpaid invoices.
        var reservedAdvances = reserved.Select(r => new ReservedOrderAdvance(r.Key, r.Value.Code, r.Value.Amount)).OrderBy(r => r.SalesOrderCode, StringComparer.Ordinal).ToList();
        var oldest = debt + reservedAdvances.Sum(r => r.Amount) <= 0
            ? null
            : unpaid.Count > 0
                ? unpaid[0].InvoiceDate
                : counted.Where(p => p.Kind == CustomerPaymentKind.PaidBack).Select(p => (DateOnly?)p.PaymentDate)
                    .Concat(standing.Where(a => a.Amount > 0).Select(a => (DateOnly?)a.AdjustmentDate)).Min();
        return new CustomerDebtAllocation(debt, unpaid, oldest, oldest is { } date ? today.DayNumber - date.DayNumber : null, reservedAdvances, coverage);
    }

    private static void Cover(List<InvoiceCoverage> coverage, Guid invoiceId, CustomerLedgerPayment payment, decimal amount)
    {
        if (amount > 0m)
        {
            coverage.Add(new InvoiceCoverage(invoiceId, payment.Id, payment.Code, payment.Method, payment.PaymentDate, payment.PaidAt, payment.StatusId, amount));
        }
    }

    /// <summary>A payment cancelled after money was paid back leaves the newest covered invoices unpaid again: their latest coverage is taken back first.</summary>
    private static void Uncover(List<InvoiceCoverage> coverage, Guid invoiceId, decimal amount)
    {
        for (var i = coverage.Count - 1; i >= 0 && amount > 0m; i--)
        {
            if (coverage[i].InvoiceId != invoiceId)
            {
                continue;
            }

            var taken = Math.Min(amount, coverage[i].Amount);
            amount -= taken;
            if (taken == coverage[i].Amount)
            {
                coverage.RemoveAt(i);
            }
            else
            {
                coverage[i] = coverage[i] with { Amount = coverage[i].Amount - taken };
            }
        }
    }

    /// <summary>
    /// The money no invoice has named yet, oldest payment first. Money paid back and debt adjustments that raise the debt take from the oldest; what the pool cannot give is a deficit
    /// that the next money repays first, so <see cref="Balance"/> is always the sum of the credits less the sum of what was taken.
    /// </summary>
    private sealed class Pool
    {
        private readonly LinkedList<(CustomerLedgerPayment? Payment, decimal Amount)> credits = new();
        private decimal deficit;

        public decimal Balance => credits.Sum(c => c.Amount) - deficit;

        public void Add(CustomerLedgerPayment? payment, decimal amount)
        {
            if (amount <= 0m)
            {
                return;
            }

            var repaid = Math.Min(amount, deficit);
            deficit -= repaid;
            if (amount - repaid > 0m)
            {
                credits.AddLast((payment, amount - repaid));
            }
        }

        public void Take(decimal amount)
        {
            while (amount > 0m && credits.First is { } first)
            {
                var taken = Math.Min(amount, first.Value.Amount);
                amount -= taken;
                if (taken == first.Value.Amount)
                {
                    credits.RemoveFirst();
                }
                else
                {
                    first.Value = (first.Value.Payment, first.Value.Amount - taken);
                }
            }

            deficit += amount;
        }

        /// <summary>Takes up to <paramref name="amount"/> from the oldest money, with the payment each part comes from.</summary>
        public List<(CustomerLedgerPayment? Payment, decimal Amount)> Spend(decimal amount)
        {
            var parts = new List<(CustomerLedgerPayment?, decimal)>();
            while (amount > 0m && credits.First is { } first)
            {
                var taken = Math.Min(amount, first.Value.Amount);
                amount -= taken;
                parts.Add((first.Value.Payment, taken));
                if (taken == first.Value.Amount)
                {
                    credits.RemoveFirst();
                }
                else
                {
                    first.Value = (first.Value.Payment, first.Value.Amount - taken);
                }
            }

            return parts;
        }
    }
}
