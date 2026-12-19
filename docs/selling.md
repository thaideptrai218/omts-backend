# Bán hàu theo yêu cầu mua: luồng và hợp đồng API cho FE

Quyết định của chủ dự án ngày 29/11/2026, Jira OMTS-223. Tài liệu này dành cho agent làm web (`omts-web`) và mobile (`omts-mobile`):
đọc xong là làm được màn hình mà không cần đọc code backend. Backend: các commit `[OMTS-223]` trên `develop` sau #171.

Tóm tắt luồng:

1. Thương lái gửi **số lồng** và **giá mỗi kg hàu** (không phải giá mỗi lồng). App hiện **số kg ước tính** = số lồng × số kg một lồng (cấu hình ở
   backend), chỉ để xem sản lượng.
2. Chủ HTX bấm **"Lập kế hoạch ngày làm"** trên yêu cầu: kế hoạch ngày làm loại **Thu hoạch** gắn với yêu cầu, mời người như mọi kế hoạch.
3. **Đủ người mới nhận đơn được.** Không đủ người, hoặc muốn đổi bất cứ gì (số lồng, giá/kg, ngày nhận), Chủ HTX **gửi điều chỉnh** cho thương lái.
4. Thương lái **đồng ý**, **gửi lại điều chỉnh** (số lồng, giá/kg, ngày nhận, lời nhắn), hoặc **từ chối** (yêu cầu bị hủy luôn).
5. Qua lại bao nhiêu lần cũng được, cho tới khi Chủ HTX nhận đơn, Chủ HTX từ chối, hoặc yêu cầu bị hủy.

## 1. Trạng thái của yêu cầu mua

`statusId` là số; không so sánh chữ `status`.

| `statusId` | Tên hiện | Ý nghĩa |
|---|---|---|
| 3201 | Chờ HTX phản hồi | Chủ HTX đang xử lý: lập kế hoạch, gửi điều chỉnh, nhận hoặc từ chối |
| 3207 | Chờ thương lái đồng ý | Chủ HTX đã gửi điều chỉnh, thương lái chưa trả lời |
| 3202 | Đã chấp nhận | Chủ HTX đã nhận đơn (`fulfilled = true` thì hiện "Đã giao đủ") |
| 3203 | Đã từ chối | Chủ HTX từ chối, có lý do |
| 3204 | Đã hủy | Thương lái hủy, thương lái từ chối điều chỉnh, hoặc Chủ HTX hủy yêu cầu do mình lập |
| 3205 | Chờ nhân viên | Luồng mời ca cũ (trước 29/11), vẫn trả lời như 3201 |
| 3206 | Đã lên đơn | Chủ HTX đã xác nhận đơn bán từ yêu cầu |

```
 Thương lái gửi / Chủ HTX lập thay khách
                │
                ▼
      ┌───────────────────┐  Chủ HTX gửi điều chỉnh   ┌────────────────────────┐
      │ 3201 Chờ HTX      │ ────────────────────────▶ │ 3207 Chờ thương lái    │
      │ phản hồi          │ ◀──────────────────────── │ đồng ý                 │
      └───────────────────┘  thương lái đồng ý,       └────────────────────────┘
        │       │       │    hoặc gửi lại điều chỉnh     │               │
 Chủ HTX│       │       │ hủy                            │ thương lái    │ Chủ HTX
 nhận   │       │       ▼                                │ từ chối       │ từ chối
 (đủ    │       │    3204 Đã hủy                         ▼               ▼
 người) ▼       ▼                                     3204 Đã hủy     3203 Đã từ chối
 3202 Đã     3203 Đã
 chấp nhận   từ chối
```

## 2. Số kg ước tính

- Số kg một lồng (`kgPerCage`) của một sản phẩm: hệ số quy đổi của đơn vị **Lồng** của sản phẩm; sản phẩm không có đơn vị Lồng thì lấy **số kg trung
  bình mỗi lồng** trong cài đặt thu hoạch của HTX (`AverageKgPerCage`).
- Số kg ước tính = số lồng × `kgPerCage`, làm tròn tới gram. Thành tiền ước tính = số kg ước tính × giá/kg, làm tròn tới đồng.
- Đây **chỉ là ước tính**. Số kg bán thật là số kg cân ở cảng (lô thu hoạch), ghi trên hóa đơn.
- Trên form (trước khi gửi), FE tự tính từ `kgPerCage` của sản phẩm. Sau khi gửi, đọc `estimate` của yêu cầu, không tự tính lại.

## 3. API theo từng bước

Mọi lỗi trả ProblemDetails có `code`. 400 MSG-GEN-01 có danh sách trường sai (tên trường ghi ở cột "Trường lỗi"); 409 là sai trạng thái (MSG-GEN-09)
hoặc form cũ (MSG06, đọc lại rồi thử lại). Mọi thao tác ghi gửi `rowVersion` đọc được lần gần nhất.

### 3.1. Thương lái chọn sản phẩm và gửi yêu cầu

`GET /api/sales-products`: danh sách sản phẩm đang bán. Mỗi sản phẩm có `id`, `name`, `availableForPurchase`, **`kgPerCage`** (mới).
**Không có giá** (SRS SALE-01 bước 1): không hiện giá niêm yết cho thương lái.

`POST /api/me/purchase-requests`

```json
{ "productId": "…", "requestedCages": 10, "pricePerKg": 50000, "pickupDate": "2026-12-02", "note": "Hàu loại 1", "clientOperationId": "…" }
```

| Trường | Luật | Trường lỗi |
|---|---|---|
| `requestedCages` | số nguyên > 0 | `Requested cages` |
| `pricePerKg` | đồng chẵn > 0. Bỏ trống thì backend lấy giá bán 1 kg của sản phẩm | `Price per kg` |
| `pickupDate` | từ hôm nay trở đi | `Pickup date` |
| `note` | tối đa 1000 ký tự | `Note` |

- 201 trả `{ request, message, messageCode }`. Gửi lại cùng `clientOperationId` thì trả 200, `replayed: true`, không tạo yêu cầu thứ hai.
- Form nên hiện ngay dưới ô số lồng: "Khoảng **250 kg** (25 kg/lồng) · thành tiền khoảng **12.500.000 đ**".
- Backend tạo luôn một **đơn bán nháp** (DH): một dòng theo kg = số kg ước tính, đơn giá = giá/kg.

### 3.2. Chủ HTX lập yêu cầu thay khách (gọi điện, đến tận nơi)

`POST /api/purchase-requests`, chỉ Chủ HTX. Body như 3.1, thêm `customerId` (hồ sơ khách đang dùng). Hủy:
`POST /api/purchase-requests/{id}/cancel` với `reason` bắt buộc, chỉ khi `canCancel = true`.

### 3.3. Chủ HTX xem yêu cầu

`GET /api/purchase-requests?statusId=3201&page=1&pageSize=20`, `GET /api/purchase-requests/{id}`. Các trường dùng cho luồng này:

| Trường | Nghĩa |
|---|---|
| `requestedCages`, `pricePerKg`, `pickupDate` | Điều kiện hiện tại của yêu cầu: lúc thương lái gửi, sau khi đồng ý điều chỉnh, hoặc sau khi thương lái gửi lại |
| `agreedCages`, `agreedPricePerKg`, `agreedPickupDate` | Điều kiện đang áp dụng. Với yêu cầu mới thì bằng ba trường trên; dùng nhóm này để hiện và để chặn số lồng khi nhận đơn |
| `estimate` | `{ kgPerCage, kg, amount }`: số kg và thành tiền ước tính của số lồng đã nhận (nếu đã nhận), không thì của số lồng đang áp dụng. `amount` null khi không có giá |
| `proposal` | Đề xuất của Chủ HTX `{ cages, pricePerKg, pickupDate, note, proposedAt, agreedAt }`. Khi `statusId = 3207` là đề xuất đang chờ; `agreedAt` khác null là đề xuất đã được đồng ý; null khi chưa đề xuất hoặc thương lái đã gửi lại |
| `counter` | `{ note, counteredAt }`: lần gần nhất thương lái gửi lại điều chỉnh; điều kiện họ gửi đã nằm ở `requestedCages`… |
| `workPlan` | Kế hoạch thu hoạch của yêu cầu `{ id, code, status, workDate, requiredPeople, staffed }`; null khi chưa lập |
| `response` | Câu trả lời của Chủ HTX khi đã nhận hoặc từ chối: `acceptedCages`, `pickupDate` (ngày giao đã chốt), `payLaterAgreed`, `note` |
| `placedByCooperative`, `canCancel` | Yêu cầu do Chủ HTX lập thay khách, và Chủ HTX hủy được |
| `salesOrderId`, `salesOrderCode` | Đơn bán nháp tạo cùng yêu cầu |

### 3.4. Lập kế hoạch ngày làm thu hoạch cho yêu cầu

Nút **"Lập kế hoạch ngày làm"** hiện khi `workPlan == null` và `statusId` là 3201, 3205 hoặc 3207. Nút mở form kế hoạch ngày làm, loại **Thu
hoạch** và yêu cầu đã chọn sẵn (mobile: `/manage/work-plans?create=Harvest&request=<id>`).

`POST /api/work-day-plans`, chỉ Chủ HTX:

```json
{ "kind": "Harvest", "purchaseRequestId": "…", "raftId": "…", "workDate": "2026-12-01", "requiredPeople": 3,
  "responsibleAccountId": "…", "startsAt": "2026-12-01T07:00:00+07:00", "expectedEndAt": "2026-12-01T13:00:00+07:00", "note": null, "clientOperationId": "…" }
```

| Luật | Lỗi |
|---|---|
| Mỗi yêu cầu một kế hoạch (chưa hủy) | 409, kèm id kế hoạch đã có |
| `workDate` không sau ngày nhận đang áp dụng; khi đang chờ thương lái (3207) thì cũng không sau ngày của đề xuất | 400 `Work date` |
| Yêu cầu phải đang 3201, 3205 hoặc 3207 | 400 `Purchase request` |
| Loại Thu hoạch mà không có `purchaseRequestId` | 409 `HARVEST_FROM_PLAN` (kế hoạch thu hoạch khác đi từ KHT) |

Sau đó mời người, xác nhận như mọi kế hoạch ngày làm. Đủ người thì kế hoạch sang `Ready` và `workPlan.staffed = true`.

Chủ HTX từ chối yêu cầu, thương lái hủy hoặc từ chối điều chỉnh: kế hoạch chưa bắt đầu (`Staffing`, `Ready`) bị **hủy theo**.

### 3.5. Chủ HTX gửi điều chỉnh

Nút **"Gửi điều chỉnh"** hiện khi `statusId = 3201`, kể cả khi đã có kế hoạch, ví dụ kế hoạch không đủ người cho số lồng đó.

`POST /api/purchase-requests/{id}/propose`

```json
{ "cages": 8, "pricePerKg": 48000, "pickupDate": "2026-12-03", "note": "Chỉ đủ người thu 8 lồng", "rowVersion": "…" }
```

| Trường | Luật | Trường lỗi |
|---|---|---|
| `cages` | 1 tới `requestedCages` (không đề xuất nhiều hơn số thương lái đang đặt) | `Proposed cages` |
| `pricePerKg` | đồng chẵn > 0 | `Proposed price per kg` |
| `pickupDate` | không bắt buộc, bỏ trống là giữ ngày hiện tại; từ hôm nay trở đi, không trước `workPlan.workDate` | `Proposed pickup date` |
| — | phải khác điều kiện hiện tại ở ít nhất một trong ba | `Proposal` |
| — | yêu cầu đã mời ca theo luồng cũ thì không đề xuất được | `Work plan` |

Thành công: trả view của Chủ HTX, `statusId = 3207`. Thương lái nhận thông báo `PURCHASE_REQUEST_PROPOSAL` (MSG-SALE-27), và SMS nếu có số.
Trong lúc chờ: Chủ HTX vẫn **từ chối** được, nhưng **không nhận đơn** được (409).

### 3.6. Thương lái trả lời điều chỉnh

`GET /api/me/purchases` (danh sách), `GET /api/me/purchase-requests/{id}`. View của thương lái có cùng nhóm điều kiện (`requestedCages`, `pricePerKg`,
`pickupDate`, `agreed*`, `estimate`, `proposal`, `counter`), thêm:

- `canAnswerProposal`: true khi có đề xuất đang chờ (3207). Chỉ hiện ba nút dưới đây khi true.
- `earliestPickupDate`: ngày nhận sớm nhất được gửi lại (ngày làm của kế hoạch thu hoạch); null khi chưa có kế hoạch, lúc đó sớm nhất là hôm nay.
- Không có thông tin nội bộ: không có kế hoạch, người làm, công nợ, số điện thoại người khác.

| Nút | API | Body | Kết quả |
|---|---|---|---|
| **Đồng ý** | `POST /api/me/purchase-requests/{id}/agree` | `{ rowVersion }` | 3201; đề xuất thành điều kiện hiện tại; đơn nháp đổi theo. Chủ HTX nhận MSG-SALE-28 |
| **Gửi lại điều chỉnh** | `POST /api/me/purchase-requests/{id}/counter` | `{ cages, pricePerKg, pickupDate, note, rowVersion }` | 3201; điều kiện thương lái gửi thay điều kiện cũ; `proposal = null`, `counter` có lời nhắn; đơn nháp đổi theo. Chủ HTX nhận `PURCHASE_REQUEST_COUNTERED` (MSG-SALE-30) |
| **Từ chối** | `POST /api/me/purchase-requests/{id}/refuse` | `{ reason, rowVersion }`, `reason` không bắt buộc | 3204 Đã hủy; đơn nháp và kế hoạch chưa bắt đầu bị hủy. Chủ HTX nhận MSG-SALE-29 |

Luật của "Gửi lại điều chỉnh":

| Trường | Luật | Trường lỗi |
|---|---|---|
| `cages` | số nguyên > 0 | `Requested cages` |
| `pricePerKg` | đồng chẵn > 0 | `Price per kg` |
| `pickupDate` | bắt buộc; từ hôm nay, không trước `earliestPickupDate` | `Pickup date` |
| `note` | tối đa 1000 ký tự | `Note` |
| — | phải khác đề xuất ở ít nhất một trong ba (giống hệt thì dùng "Đồng ý") | `Counter` |

Form "Gửi lại điều chỉnh" nên điền sẵn theo đề xuất của HTX và hiện số kg, thành tiền ước tính như form gửi yêu cầu.

### 3.7. Chủ HTX nhận đơn

Nút **"Nhận đơn"** chỉ bấm được khi `statusId` là 3201 hoặc 3205 **và** `workPlan.staffed = true`. Chưa đủ người thì hiện lý do và nút
"Xem kế hoạch, mời người", hoặc "Gửi điều chỉnh".

`POST /api/purchase-requests/{id}/accept`

```json
{ "acceptedCages": 8, "pickupDate": "2026-12-03", "payLaterAgreed": false, "note": null, "rowVersion": "…" }
```

| Luật | Trường lỗi |
|---|---|
| `acceptedCages` từ 1 tới `agreedCages` | `Accepted cages` |
| `pickupDate` từ hôm nay, không trước `workPlan.workDate` | `Pickup date` |
| `payLaterAgreed` bắt buộc | `Pay later` |
| Chưa có kế hoạch, hoặc kế hoạch chưa đủ người | `Work plan` |

Từ chối: `POST /api/purchase-requests/{id}/decline` với `note` (lý do) bắt buộc; được cả khi 3201, 3205 và 3207.

## 4. Nút theo trạng thái

| `statusId` | Chủ HTX | Thương lái |
|---|---|---|
| 3201 | Lập kế hoạch (khi chưa có) / Xem kế hoạch · Gửi điều chỉnh · Nhận đơn (khi `workPlan.staffed`) · Từ chối · Hủy (khi `canCancel`) | Hủy (khi `canCancel`) |
| 3207 | Lập kế hoạch (khi chưa có) / Xem kế hoạch · Từ chối · Hủy (khi `canCancel`). Hiện "Đang chờ thương lái trả lời" | Đồng ý · Gửi lại điều chỉnh · Từ chối (khi `canAnswerProposal`) · Hủy |
| 3205 | Như 3201, trừ Gửi điều chỉnh | Hủy |
| 3202, 3206 | Xem đơn bán | Xem |
| 3203, 3204 | Chỉ xem, có lý do | Chỉ xem, có lý do |

## 5. Thông báo

| `type` | Người nhận | Mã | Bấm vào mở |
|---|---|---|---|
| `PURCHASE_REQUEST_PROPOSAL` | Thương lái | MSG-SALE-27 | Yêu cầu trong "Mua hàng của tôi", có ba nút trả lời |
| `PURCHASE_REQUEST_PROPOSAL_ANSWERED` | Chủ HTX | MSG-SALE-28 (đồng ý), MSG-SALE-29 (từ chối) | Yêu cầu mua; sau khi đồng ý thì lập hoặc xem kế hoạch |
| `PURCHASE_REQUEST_COUNTERED` (mới) | Chủ HTX | MSG-SALE-30 | Yêu cầu mua, để trả lời điều kiện thương lái gửi lại |

`messageParams` của MSG-SALE-30: `customer_name`, `request_code`, `cages`, `price_per_kg`, `pickup_date` (yyyy-MM-dd), `note`. Của MSG-SALE-27:
`cooperative_short_name`, `requested_cages`, `product_name`, `proposed_cages`, `proposed_price_per_kg`, `note`. Của MSG-SALE-28/29: `customer_name`,
`request_code`, `proposed_cages`, `proposed_price_per_kg`, `agreed`, `reason`. Câu hiển thị tiếng Việt do FE dựng từ các tham số này.

## 6. Thay đổi so với #171 (FE nào đã làm theo #171 thì sửa)

| #171 | Bây giờ |
|---|---|
| `pricePerCage` (gửi và đọc) | `pricePerKg` |
| `agreedPricePerCage` | `agreedPricePerKg` |
| `proposal.pricePerCage` | `proposal.pricePerKg`, thêm `proposal.pickupDate` |
| Trường lỗi `Price per cage`, `Proposed price per cage` | `Price per kg`, `Proposed price per kg` |
| Dòng đơn nháp theo đơn vị Lồng, giá mỗi lồng | Dòng theo kg, số kg ước tính × giá/kg |
| Đề xuất bị chặn khi đã có kế hoạch (`Work plan`) | Đề xuất được cả khi đã có kế hoạch |
| Thương lái chỉ đồng ý hoặc từ chối | Thêm "Gửi lại điều chỉnh" (`/counter`) |
| Không lập kế hoạch khi đang 3207 | Lập được, ngày làm không sau ngày của đề xuất |
| — | Mới: `estimate`, `agreedPickupDate`, `counter`, `earliestPickupDate` (thương lái), `kgPerCage` (sản phẩm) |

Yêu cầu đã có giá theo lồng (đã chạy #171 trên staging) được migration đổi sang giá/kg: chia cho số kg một lồng của sản phẩm.

## 7. Checklist cho FE

- [ ] Model: đổi tên trường như mục 6, thêm `estimate`, `agreedPickupDate`, `counter`, `earliestPickupDate`, `proposal.pickupDate`, `kgPerCage`.
- [ ] Form gửi yêu cầu (thương lái) và form lập thay khách (Chủ HTX): ô "Giá mỗi kg (đồng)", dòng ước tính kg và thành tiền cập nhật khi gõ số lồng.
- [ ] Yêu cầu (Chủ HTX): khối kế hoạch thu hoạch (lập / xem, đủ người hay chưa), nút theo mục 4, nút "Nhận đơn" khóa khi chưa đủ người.
- [ ] Sheet "Gửi điều chỉnh": số lồng (tối đa `requestedCages`), giá/kg, ngày nhận (không trước ngày làm của kế hoạch), lời nhắn.
- [ ] Mua hàng của tôi (thương lái): khối đề xuất của HTX, ba nút Đồng ý / Gửi lại điều chỉnh / Từ chối, form gửi lại điền sẵn theo đề xuất.
- [ ] Form kế hoạch ngày làm: loại Thu hoạch chọn yêu cầu (3201, 3205, 3207 chưa có kế hoạch), ngày làm không sau ngày nhận.
- [ ] Thông báo: thêm `PURCHASE_REQUEST_COUNTERED`; sửa câu của MSG-SALE-27/28 theo giá/kg.
- [ ] Mã lỗi: dịch các tên trường mới (`Price per kg`, `Proposed price per kg`, `Proposed pickup date`, `Counter`).

## 8. Còn mở

- SRS chưa có trạng thái 3207 và MSG-SALE-27..30.
- Ghi lô thu hoạch cho kế hoạch Thu hoạch lập thẳng cho yêu cầu (không qua KHT) chưa có màn hình.
- Đổi ngày làm của kế hoạch sau khi đã lập không kiểm tra lại với ngày nhận của yêu cầu.
