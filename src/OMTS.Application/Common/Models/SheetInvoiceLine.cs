namespace OMTS.Application.Common.Models;

/// <summary>An invoice line that sells the kg of a weighing sheet, on an invoice that stands (not Cancelled).</summary>
public sealed record SheetInvoiceLine(Guid SheetId, Guid ProductId, decimal Kg, Guid InvoiceId, string InvoiceCode);
