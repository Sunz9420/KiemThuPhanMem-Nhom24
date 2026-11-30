# 03. Mô hình FSM vòng đời đơn hàng (đầu vào cho K02)

Nguồn: `OrderProcessingService.cs` (OPS), `Nop.Core/Domain/{Orders,Payments,Shipping}`. Tag `release-4.70.5`.

## 1. Ba biến trạng thái
| Biến | Giá trị (mã) |
|---|---|
| **OrderStatus** | Pending (10), Processing (20), Complete (30), Cancelled (40) |
| **PaymentStatus** | Pending (10), Authorized (20), Paid (30), PartiallyRefunded (35), Refunded (40), Voided (50) |
| **ShippingStatus** | ShippingNotRequired (10), NotYetShipped (20), PartiallyShipped (25), Shipped (30), Delivered (40) |

`OrderStatus` không đổi trực tiếp theo sự kiện mà được **tính lại** trong `CheckAndSaveOrderStatusAsync` (gọi qua `CheckOrderStatusAsync`) sau mỗi thao tác thanh toán/giao hàng.

## 2. Quy tắc tính OrderStatus (`CheckAndSaveOrderStatusAsync`)
```
completed = (PaymentStatus == Paid) AND
            ( ShippingStatus == ShippingNotRequired
              OR (CompleteOrderWhenDelivered ? ShippingStatus == Delivered
                                             : ShippingStatus ∈ {Shipped, Delivered}) )

if OrderStatus == Pending:
    if PaymentStatus ∈ {Authorized, Paid}              → Processing
    if ShippingStatus ∈ {PartiallyShipped, Shipped, Delivered} → Processing
if OrderStatus ∈ {Cancelled, Complete}: không đổi, thoát
if completed → Complete
```
Hệ quả: một lần gọi có thể đi **Pending → Processing → Complete** (ví dụ đơn đã Paid, không cần giao hàng).

## 3. Sơ đồ trạng thái
```mermaid
stateDiagram-v2
    [*] --> Pending: PlaceOrderAsync
    Pending --> Processing: Payment Authorized/Paid<br/>hoặc đã Ship (CheckOrderStatus)
    Pending --> Complete: Paid và không cần giao hàng<br/>(đi qua Processing trong cùng lần gọi)
    Processing --> Complete: completed = true<br/>(Paid + Delivered; hoặc Shipped nếu tắt CompleteOrderWhenDelivered)
    Pending --> Cancelled: CancelOrderAsync
    Processing --> Cancelled: CancelOrderAsync
    Complete --> Cancelled: CancelOrderAsync (code cho phép)
    Cancelled --> Cancelled: CancelOrderAsync ném NopException
    Cancelled --> [*]
    note right of Cancelled
        Không có chuyển tự động ra khỏi Cancelled/Complete.
        Admin ChangeOrderStatus gán thẳng bất kỳ trạng thái
        (bỏ qua các guard).
    end note
```

## 4. Guard (điều kiện cho phép thao tác)
| Thao tác | Điều kiện cho phép | Khi vi phạm | Nguồn (OPS) |
|---|---|---|---|
| `CancelOrderAsync` | OrderStatus ≠ Cancelled | `NopException("Cannot do cancel for order.")` | `CanCancelOrder` |
| `MarkOrderAsPaidAsync` | OrderStatus ≠ Cancelled **và** PaymentStatus ∉ {Paid, Refunded, Voided} | `NopException("You can't mark this order as paid")` | `CanMarkOrderAsPaid` |
| `MarkAsAuthorizedAsync` | OrderStatus ≠ Cancelled **và** PaymentStatus = Pending | NopException | `CanMarkOrderAsAuthorized` |
| `CaptureAsync` | OrderStatus ∉ {Cancelled, Pending}, PaymentStatus = Authorized, plugin hỗ trợ capture | lỗi trả về / không thực hiện | `CanCaptureAsync` |
| `VoidAsync` / `VoidOfflineAsync` | OrderTotal ≠ 0 và PaymentStatus = Authorized (không kiểm tra OrderStatus) | NopException | `CanVoidAsync`, `CanVoidOffline` |
| `RefundAsync` / `RefundOfflineAsync` | OrderTotal ≠ 0, RefundedAmount = 0, PaymentStatus = Paid (không kiểm tra OrderStatus) | NopException | `CanRefundAsync`, `CanRefundOffline` |
| `ShipAsync(shipment)` | Không phải pickup-in-store; shipment chưa shipped | `Exception("...already shipped")` | `ShipAsync` |
| `DeliverAsync(shipment)` | Shipment đã shipped (hoặc ready-for-pickup); chưa delivered | `Exception("...not shipped yet / already delivered")` | `DeliverAsync` |

## 5. Ma trận chuyển đổi trạng thái (OrderStatus)
Cấu hình mặc định khi cài đặt (`InstallationService`): `CompleteOrderWhenDelivered = true` (đơn chỉ Complete khi đã Delivered). Cột "Loại": **V** = hợp lệ (happy/alternative), **G** = bị guard chặn (negative), **O** = hành vi cần kiểm chứng bằng test.

| ID | Trạng thái đầu (Order / Payment / Shipping) | Sự kiện | Kết quả mong đợi (theo code) | Loại |
|---|---|---|---|---|
| T01 | (giỏ hàng có hàng) | `PlaceOrderAsync`, plugin trả Pending, cần giao hàng | Order = **Pending**; tồn kho giảm; giỏ hàng trống | V |
| T02 | (giỏ hàng có hàng) | `PlaceOrderAsync`, tổng tiền = 0 hoặc plugin trả Paid, **không cần giao hàng** | Order = **Complete** (qua Processing trong cùng lần gọi) | V |
| T03 | Pending / Pending / NotYetShipped | `MarkOrderAsPaidAsync` | Order = **Processing**; Payment = Paid; PaidDateUtc có giá trị | V |
| T04 | Pending / Pending / NotYetShipped | `MarkAsAuthorizedAsync` | Order = **Processing**; Payment = Authorized | V |
| T05 | Pending / Pending / NotYetShipped | `ShipAsync` | Order = **Processing**; Shipping = Shipped (chưa trả tiền) | O |
| T06 | Processing / Paid / NotYetShipped | `ShipAsync` (hết hàng cần giao) | Shipped; Order giữ **Processing** (cấu hình mặc định `true`) | V |
| T07 | Processing / Paid / Shipped | `DeliverAsync` | Delivered; Order = **Complete** | V |
| T08 | Processing / Paid / NotYetShipped, `CompleteOrderWhenDelivered = false` | `ShipAsync` | Order = **Complete** ngay khi Shipped (cấu hình biên) | V |
| T09 | Processing / Authorized | `CaptureAsync` | Payment = Paid; Order giữ Processing hoặc lên Complete tùy giao hàng | V |
| T10 | Pending | `CancelOrderAsync` | Order = **Cancelled**; tồn kho được trả lại | V |
| T11 | Processing | `CancelOrderAsync` | Order = **Cancelled**; Payment **giữ nguyên** (không tự hoàn tiền) | V |
| T12 | Complete | `CancelOrderAsync` | Order = **Cancelled** (cho phép) | O |
| T13 | Cancelled | `CancelOrderAsync` | NopException; trạng thái không đổi | G |
| T14 | Cancelled | `MarkOrderAsPaidAsync` | NopException; Payment không đổi | G |
| T15 | Cancelled | `MarkAsAuthorizedAsync` | NopException | G |
| T16 | Processing / Paid | `MarkOrderAsPaidAsync` | NopException (đã Paid) | G |
| T17 | Pending / Pending | `CaptureAsync` | Không cho phép (OrderStatus = Pending) | G |
| T18 | Cancelled / Paid | `RefundAsync` | Cho phép (guard không xét OrderStatus): Payment = Refunded, Order vẫn Cancelled | O |
| T19 | Cancelled / Shipping chưa gửi | `ShipAsync` | Code không kiểm tra OrderStatus: cần chạy test để xác nhận | O |
| T20 | Shipment đã shipped | `ShipAsync` lần hai | Exception "already shipped" | G |
| T21 | Shipment chưa shipped | `DeliverAsync` | Exception "not shipped yet" | G |

> Các dòng **O** là chỗ K02 có giá trị nhất: so sánh *mô hình mong đợi* với *hành vi thực* và phân loại "thiết kế hợp lý" hay "lỗ hổng". Tuyệt đối không gán nhãn lỗi trước khi chạy test (đề bài, phụ lục 3, K14 áp dụng nguyên tắc tương tự: lọc khác biệt hợp lệ trước).

## 6. Invariant dùng cho test
| ID | Invariant |
|---|---|
| I1 | `OrderStatus` luôn thuộc {10, 20, 30, 40} |
| I2 | Thao tác bị guard chặn thì **trạng thái Order không đổi** |
| I3 | Sau `CheckOrderStatusAsync`, nếu Payment = Paid thì `PaidDateUtc` có giá trị |
| I4 | Cancelled không tự thoát ra khỏi Cancelled qua `CheckOrderStatusAsync` |
| I5 | Complete chỉ đạt được qua `CheckAndSaveOrderStatusAsync` khi Payment = Paid |
| I6 | Hủy đơn chưa giao: tồn kho sau hủy = tồn kho trước khi đặt (sản phẩm có quản lý tồn kho) |
| I7 | `CancelOrderAsync` không đổi `PaymentStatus` |

## 7. Chuỗi hành động cho harness (≥ 3 nhánh, yêu cầu của K02)
| Chuỗi | Hành động | Kỳ vọng cuối |
|---|---|---|
| S1 (happy, có giao hàng) | Place → MarkPaid → Ship → Deliver | Complete (T01, T03, T06, T07) |
| S2 (hủy sớm) | Place → Cancel → MarkPaid | Cancelled; bước cuối ném lỗi (T01, T10, T14) |
| S3 (hủy sau xử lý) | Place → MarkPaid → Cancel | Cancelled; Payment = Paid (T03, T11) |
| S4 (hủy đơn hoàn tất) | Place → MarkPaid → Ship → Deliver → Cancel | Cancelled (T07, T12) |
| S5 (không cần giao hàng) | Place với tổng = 0 | Complete ngay (T02) |
| S6 (guard giao hàng) | Place → MarkPaid → Ship → Ship | Lần hai ném lỗi (T20) |
| S7 (quan sát) | Place → Cancel → Ship | Ghi lại hành vi thực (T19) |

**Phủ trạng thái:** Pending, Processing, Complete, Cancelled đều xuất hiện (S1–S5). **Phủ chuyển đổi:** T01–T03, T06–T07, T10–T14, T20 (mục tiêu chuyển đổi hợp lệ + guard ≥ 80% bảng).

## 8. Gợi ý nối sang code test (cho thành viên viết harness)
- Đặt test trong `src/Tests/Nop.Tests/Nop.Services.Tests/Orders/` để dùng `BaseNopTest` (SQLite in-memory).
- Dùng `IOrderProcessingService`, không dùng `IOrderService`, cho các chuyển trạng thái.
- Test gốc `EnsureOrderCanOnlyBeCancelledWhenOrderStatusIsNotCanCelledYet` đã khẳng định T12, T13: dùng làm đối chứng cho mô hình.
- Admin `ChangeOrderStatus` nằm ở Controller, ngoài phạm vi service test: ghi trong báo cáo như hành vi quan sát, không đưa vào harness cấp service.
