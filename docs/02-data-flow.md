# Luồng dữ liệu 5 nghiệp vụ trọng tâm (R04 – vòng đời đơn hàng)

Ký hiệu trạng thái: `(Os, Ps, Ss)` = (OrderStatus, PaymentStatus, ShippingStatus).
Tên lớp và hàm lấy từ báo cáo v14. **Đối chiếu từng tên với mã nguồn trước khi chèn vào báo cáo.**
GitHub hiển thị trực tiếp các khối Mermaid bên dưới.

## 1. Đặt hàng

```mermaid
flowchart LR
  A[Khách hàng] --> B[CheckoutController]
  B --> C[OrderProcessingService.PlaceOrderAsync]
  C --> D[(CSDL: Order, OrderItem)]
  C --> E["Trạng thái: Pending, Pending, NotYetShipped hoặc ShippingNotRequired"]
```

## 2. Ghi nhận thanh toán

```mermaid
flowchart LR
  A[Admin hoặc cổng thanh toán] --> B[MarkOrderAsPaidAsync]
  B --> G{CanMarkOrderAsPaid?}
  G -- không --> X[Ném NopException, giữ nguyên trạng thái]
  G -- có --> C["Ps = Paid, gán PaidDateUtc"]
  C --> D[CheckOrderStatusAsync]
  D --> E["Os = Processing hoặc Complete"]
```

## 3. Ủy quyền thanh toán

```mermaid
flowchart LR
  A[Admin hoặc cổng thanh toán] --> B[MarkAsAuthorizedAsync]
  B --> C["Ps = Authorized"]
  C --> D[CheckOrderStatusAsync]
  D --> E["Os = Processing"]
  B -.-> W["Không gọi CanMarkOrderAsAuthorized ở tầng Service (điểm lệch K02)"]
```

## 4. Giao hàng

```mermaid
flowchart LR
  A[Admin] --> B[Tạo Shipment]
  B --> C[ShipAsync]
  C --> D["Ss = Shipped"]
  D --> E[DeliverAsync]
  E --> F["Ss = Delivered"]
  D --> G[CheckOrderStatusAsync]
  F --> G
  G --> H["Os phụ thuộc Ps và CompleteOrderWhenDelivered"]
```

## 5. Hủy đơn

```mermaid
flowchart LR
  A[Admin] --> B[CancelOrderAsync]
  B --> G{CanCancelOrder?}
  G -- không --> X[Ném NopException]
  G -- có --> C["Os = Cancelled, giữ nguyên Ps và Ss"]
```

## Điểm hội tụ

Cả 5 luồng đi qua `OrderProcessingService`; các luồng 2, 3, 4 đều gọi `CheckAndSaveOrderStatusAsync` để đồng bộ `Os`.

## Sơ đồ trạng thái theo OrderStatus (từ 19 cung quan sát, rút gọn)

```mermaid
stateDiagram-v2
  [*] --> Pending
  Pending --> Processing: MarkPaid, Authorize, Ship
  Pending --> Complete: MarkPaid (ShippingNotRequired)
  Pending --> Cancelled: Cancel
  Processing --> Processing: Authorize, MarkPaid, Ship, Deliver (chưa Paid)
  Processing --> Complete: MarkPaid, Deliver (đã Paid)
  Processing --> Cancelled: Cancel
  Complete --> Cancelled: Cancel
  Cancelled --> Cancelled: Ship, Deliver, Cancel[chặn], MarkPaid[chặn]
```
