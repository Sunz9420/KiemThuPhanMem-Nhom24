# 04. Test harness K02 (Phần F)

File test: `src/Tests/Nop.Tests/Nop.Services.Tests/Orders/OrderLifecycleModelBasedTests.cs`

## Cách hoạt động
1. `OrderFsmModel` là mô hình FSM viết **độc lập** theo `03-fsm-order.md` (không gọi code của nopCommerce).
2. Harness sinh **mọi chuỗi sự kiện độ dài ≤ 3** từ tập {MarkPaid, Authorize, Cancel, Ship, Deliver}, chỉ giữ chuỗi **thực tế** (Ship tối đa một lần, Deliver phải sau Ship), cộng tập rút gọn cho đơn không cần giao hàng: 83 + 39 = 122 chuỗi.
3. Với mỗi bước: chạy `IOrderProcessingService` thật trên đơn seed, so sánh (OrderStatus, PaymentStatus, ShippingStatus) và việc thao tác bị chặn hay không với mô hình.
4. Kiểm tra invariant: guard chặn thì không đổi trạng thái; Paid thì có `PaidDateUtc`; đủ 4 trạng thái được phủ.
5. Xuất log vào thư mục chạy test: `k02-trace.csv` (từng bước), `k02-transition-coverage.txt` (các chuyển đổi đã phủ).

| Test | Mục đích |
|---|---|
| `K02_Guards_MatchModel_ForAllStateCombinations` | Guard `CanCancelOrder`, `CanMarkOrderAsPaid`, `CanMarkOrderAsAuthorized` trên mọi tổ hợp 4×6×5 |
| `K02_AllSequencesUpToLength3_MatchFsmModel` | Trọng tâm: sinh chuỗi, so với mô hình, xuất log/coverage |
| `S1` … `S7` | Kịch bản có tên (docs/03 mục 7) |
| `K02_CompleteOrderWhenDelivered_True/False_...` | Hai cấu hình biên (T06, T08) |

## Chạy (máy cần .NET SDK 8.0.426, có internet lần đầu để restore NuGet)
```bash
dotnet test src/Tests/Nop.Tests/Nop.Tests.csproj \
  --filter "FullyQualifiedName~OrderLifecycleModelBasedTests" \
  --logger "console;verbosity=detailed" --logger "trx;LogFileName=k02.trx"
```
Log CSV nằm ở `src/Tests/Nop.Tests/bin/Debug/net8.0/` (hoặc thư mục `WorkDirectory` in ra ở dòng `[K02] log:`).

## Giới hạn đã biết (ghi vào báo cáo)
- Test cấp service, dùng CSDL test SQLite có sẵn dữ liệu seed, không qua UI.
- Sự kiện `Ship`/`Deliver` mô phỏng **hệ quả** của `ShipAsync`/`DeliverAsync` (đặt ShippingStatus rồi gọi `CheckOrderStatusAsync`) vì hai hàm thật cần Shipment và order item. Hai hàm thật được kiểm tra riêng ở S6 (nhánh guard).
- `ShipAsync` trên đơn đã hủy chưa kiểm chứng trực tiếp (T19), mới kiểm chứng phần `CheckOrderStatusAsync` (S7).
- Admin `ChangeOrderStatus` ở Controller, ngoài phạm vi.
