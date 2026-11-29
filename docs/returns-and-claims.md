# Sales returns, quality claims and refunds: flow and API contract for the web and mobile agents

Owner decisions of 30/11/2026. Read this and you can build the screens without reading the backend code. Wider rules: [api-behaviour-reference.md](api-behaviour-reference.md) (sections "Quality claims", "Sales returns" and "Price adjustments of a quality claim").

## 1. What changed

1. A sales return still takes the **whole** invoice (no partial return).
2. The money of a return **and** of a claim price cut is shared in two parts:
   - `debtPart`: taken off what the customer owes at that moment (the unpaid part of this invoice counts as owed), then
   - `refundPart`: the rest, **paid back at once** with a payment voucher in the cash book (a `PaidBack` customer payment, code `PT000123`, "Chi tiền khách hàng"). The amount is exactly `refundPart`; the method (cash or bank transfer) is chosen in the request.
   - An unpaid invoice is all debt, a fully paid invoice is all refund, a partly paid one is split. If the customer owes on other invoices, the paid money pays that first.
   - Cancelling a return or an adjustment reverses both: the debt goes back and the voucher is cancelled.
3. A claim is linked to its outcome. A **return** made with `qualityClaimId`, or a **price adjustment** (new record, `GG000123`), moves the claim from **Accepted (3703)** to **Resolved (3706)**; cancelling it moves the claim back to Accepted.
4. The staff view of a claim shows the invoice code, the order code, the linked return or adjustment (amount, debt part, refund part, voucher code) and, for each invoice line, the lot and the raft (to investigate).
5. A return has a default outcome for the screen: `ThrownAway` (the Owner leans to discarding). Each line stays a choice.
6. The claim list has a status filter and counts for a badge.

## 2. Claim statuses

| `statusId` | Name | Meaning |
|---|---|---|
| 3701 | Awaiting response | The Owner has not answered (the badge) |
| 3702 | Rejected | The Owner rejected it (final) |
| 3704 | Offer made | The Owner proposed a return or a price cut; the trader has not answered |
| 3705 | Offer declined | The trader declined (final) |
| 3703 | Accepted | The trader accepted; the Owner can now carry it out |
| 3706 | Resolved | A return or price adjustment that stands carries it out (new) |

`Accepted` is not final any more: Resolved goes back to Accepted when the return or the price adjustment is cancelled. Compare `statusId`, never the text.

## 3. Claim list and badge (Owner, Zone Manager)

`GET /api/quality-claims?statusId=&page=&pageSize=`: Awaiting response first, then newest. Besides `items`, `total`, `page`, `pageSize`, `message`, `messageCode` it has:

```json
"counts": { "total": 14, "awaitingResponse": 3, "offerMade": 1, "accepted": 2, "resolved": 6, "offerDeclined": 1, "rejected": 1 }
```

The counts are for the zones the caller views and ignore `statusId`, so the filter tabs can show all of them from one call. `GET /api/quality-claims/counts` returns the same object alone (menu badge: show `awaitingResponse`).
A row of the list has `invoice { id, code, salesOrderId, salesOrderCode }` (the order fields are null for an invoice without an order).

## 4. Claim detail (staff)

`GET /api/quality-claims/{id}` (QUALITY_CLAIMS View) adds to what it already had:

```json
{
  "status": "Resolved", "statusId": 3706, "rowVersion": "...",
  "invoice": {
    "id": "...", "code": "HD000123", "salesOrderId": "...", "salesOrderCode": "DH000045", "total": 9500000,
    "lines": [
      { "productName": "Hàu thương phẩm", "lotCode": "KV01-B01-20261026", "kg": 200, "unitPrice": 30000, "amount": 6000000,
        "lotId": "...", "raftId": "...", "raftCode": "B01" }
    ]
  },
  "resolution": {
    "kind": "PriceAdjustment",            // or "Return"
    "id": "...", "code": "GG000003", "amount": 500000,
    "debtPart": 200000, "refundPart": 300000,
    "voucherId": "...", "voucherCode": "PT000321",   // null when refundPart is 0
    "recordedAt": "2026-11-30T09:12:00+07:00"
  }
}
```

`resolution` is null until the claim is Resolved. The trader's own view (`/api/me/quality-claims`) never fills the order, lot and raft fields (they stay null) and has no `resolution`; it only shows the new status (`Resolved`, 3706).

## 5. Carrying out a return offer (`ReturnAllGoods`, claim Accepted)

Use the existing return screen. Preview first:

`GET /api/sales-invoices/{invoiceId}/sales-return/preview` (`?customerId=` for a walk-in invoice) now also answers

```json
{ "value": 1000000, "customerDebt": 0, "debtAfter": 0, "owedBackAfter": 0,
  "debtPart": 0, "refundPart": 1000000,
  "defaultOutcome": "ThrownAway",
  "qualityClaims": [ { "id": "...", "code": "KN000012", "statusId": 3703, "offer": "ReturnAllGoods" } ] }
```

- Preselect `defaultOutcome` on every line; the user may change any line.
- If `refundPart` is above 0 show a required choice "Cash / Bank transfer" (`refund.method`), with an optional bank reference and bank account for a transfer. If it is 0, hide it.
- `debtAfter` already counts the refund voucher.

`POST /api/sales-invoices/{invoiceId}/sales-return` (201 as before: `{ return, debtAfter, owedBack, message, messageCode }`):

```json
{
  "reason": "Oysters arrived dead",
  "rowVersion": "...",
  "outcome": "ThrownAway",                       // optional: the outcome of every line that names none
  "lines": [ { "invoiceLineId": "...", "outcome": "BackForSale" }, { "invoiceLineId": "..." } ],
  "qualityClaimId": "...",                       // optional: the claim this return carries out
  "refund": { "method": "Cash" },                // or { "method": "OtherTransfer", "bankReference": "FT2611", "cashAccountId": "..." }
  "customerId": null, "ownerAgreed": false, "thrownAwayLots": null
}
```

- Every invoice line needs an outcome, from the line or from `outcome` (else 400 `Lines`).
- `qualityClaimId`: the claim must be on this invoice, Accepted, with the offer `ReturnAllGoods` (400 MSG-GEN-01 `Quality claim` for another invoice or another offer; 409 MSG-GEN-09 when it is not Accepted, for example already Resolved). The claim becomes Resolved in the same save.
- `refund` is read only when `refundPart` is above 0 (400 `Refund method`, `Refund bank reference` or `Refund cash account` when it is wrong or missing). It is ignored when `refundPart` is 0, so a client may always send it. `cashAccountId` must be an active Bank account of the cash book and only a transfer may name one.
- The existing questions are unchanged (409 `ownerAgreed`, `thrownAwayLots`, walk-in `customerId`).

The return view (`GET /api/sales-returns/{id}`, the `return` of the answer, the list item is unchanged) has new fields: `debtPart`, `refundPart`, `voucherId`, `voucherCode` (null when nothing was paid back or the voucher was cancelled), `qualityClaim { id, code }` (null without a claim). A return recorded before this change has `debtPart = value`, `refundPart = 0` and no voucher.

`POST /api/sales-returns/{id}/cancel` (Owner, unchanged payload): also cancels the voucher and moves a Resolved claim back to Accepted.

## 6. Carrying out a price cut offer (`PriceCutWholeInvoice`, claim Accepted), Owner only

The old SALE-07 price cut (`PUT /api/sales-invoices/{id}/correction`) stays for a cut with no claim. For a claim use the new record.

1. `GET /api/sales-price-adjustments/preview?claimId=...&amount=...` (`amount` optional, default: the amount of the offer):

```json
{ "claimId": "...", "claimCode": "KN000012", "invoiceId": "...", "invoiceCode": "HD000123", "invoiceTotal": 9500000,
  "offerAmount": 500000, "amount": 500000, "customerDebt": 200000,
  "debtPart": 200000, "refundPart": 300000, "debtAfter": 0, "owedBackAfter": 0, "claimRowVersion": "..." }
```

2. `POST /api/sales-price-adjustments` (201):

```json
{ "claimId": "...", "amount": 500000, "reason": "Price cut accepted by the trader",
  "rowVersion": "<claimRowVersion>", "refund": { "method": "OtherTransfer", "bankReference": "FT2611" } }
```

   Answer: `{ "adjustment": { ...see below }, "debtAfter": 0, "owedBack": 0, "message": "...", "messageCode": "MSG-GEN-05" }`.
   - `amount` is the amount the trader accepted: leave it out or send the same value (anything else is 400 `Amount`); it is at most the invoice total.
   - `rowVersion` is the claim's `rowVersion` (409 MSG06 when stale).
   - Errors: 409 MSG-GEN-09 when the claim is not Accepted or the invoice is not Completed; 400 `Quality claim` for a return offer; 409 MSG-SALE-20 when the invoice has a sales return; 400 `Reason`; the refund errors of section 5.
   - Effects in one save: the amount comes off the invoice total (the invoice shows it in `priceCuts` and `corrections`), the customer debt falls by `debtPart`, the voucher of `refundPart` is paid, the claim becomes Resolved.
3. `GET /api/sales-price-adjustments/{id}` (QUALITY_CLAIMS View in the zone of the invoice):

```json
{ "id": "...", "code": "GG000003", "claimId": "...", "claimCode": "KN000012",
  "invoiceId": "...", "invoiceCode": "HD000123", "salesOrder": { "id": "...", "code": "DH000045" },
  "customer": { "id": "...", "code": "KH000010", "name": "Anh Tùng" }, "zoneCode": "KV01",
  "adjustmentDate": "2026-11-30", "reason": "...", "amount": 500000, "debtPart": 200000, "refundPart": 300000,
  "voucherId": "...", "voucherCode": "PT000321", "invoiceTotal": 9000000,
  "cancelled": false, "cancelledAt": null, "cancelReason": null, "canCancel": true, "rowVersion": "..." }
```

4. `POST /api/sales-price-adjustments/{id}/cancel` `{ "reason": "...", "rowVersion": "..." }` (Owner): the cut comes off the invoice, the voucher is cancelled, the claim is Accepted again. 409 MSG-GEN-09 when already cancelled; 409 MSG-SALE-20 when the invoice has a sales return now; MSG06 when stale.

## 7. Buttons by claim status (Owner)

| Claim | Offer | Show |
|---|---|---|
| Awaiting response | - | Respond (accept with an offer / reject), as before |
| Accepted | `ReturnAllGoods` | "Create return" (opens the return screen with `qualityClaimId`) |
| Accepted | `PriceCutWholeInvoice` | "Record price cut" (preview, then POST) |
| Resolved | any | The `resolution` block with a link to the return or the adjustment, and its "Cancel" (return: `POST /api/sales-returns/{id}/cancel`, adjustment: `.../cancel`) |

A Zone Manager only views claims; a Zone Manager may still record a return (with `ownerAgreed`), but only the Owner records a price adjustment.

## 8. Notes

- Money that the invoice holds of the advance of an open order is not refunded: it goes back to that advance and counts in `debtPart`.
- The refund voucher is a normal customer payment of kind `PaidBack`: it appears in the cash book (`CustomerPaidBack`), in the customer statement and in the payment list, with `note` = the code of the return or adjustment.
- Migration `ClaimsReturnsRefunds` is additive.
