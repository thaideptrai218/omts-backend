using OMTS.Domain.Enums;

namespace OMTS.Application.Features.Sales.Refunds;

/// <summary>
/// How the part of a return or a price cut that the customer debt cannot take is paid back. It is read only when there is something to pay back; the amount is always exactly that part.
/// </summary>
/// <param name="Method"><c>Cash</c> or <c>OtherTransfer</c> (bank transfer).</param>
/// <param name="BankReference">A transfer only: the reference of the bank, optional.</param>
/// <param name="CashAccountId">A transfer only: the Bank account of the cash book the money was paid from, optional.</param>
/// <remarks>
/// Optional (BF-05.1, decision of 01/12/2026): without a method nothing is paid back when the return or the price cut is saved; the part the debt cannot take is owed back to the customer, and the
/// Accountant, told by MSG-SALE-18 or MSG-CLAIM-05, pays it back in DEBT-02.3 or keeps it for the next invoices.
/// </remarks>
public sealed record SalesRefundInput(CustomerPaymentMethod? Method, string? BankReference = null, Guid? CashAccountId = null);
