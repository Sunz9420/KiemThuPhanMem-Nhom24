# KiemThuPhanMem-Nhom24

Bài tập lớn môn Kiểm thử phần mềm – Trường Đại học Đà Lạt – GVHD: ThS. Nguyễn Thế Lâm

**Đề tài:** R04 (nopCommerce) + K02 (Stateful / Model-Based Testing)
**Phạm vi:** vòng đời đơn hàng (OrderStatus × PaymentStatus × ShippingStatus), tầng `OrderProcessingService`.

## 1. Thành viên

| MSSV | Họ tên | Vai trò |
|---|---|---|
| 2312622 | Nguyễn Đức Hoàng | Nhóm trưởng: môi trường, test harness, chạy test, root cause, báo cáo |
| 2312631 | Nguyễn Trần Quỳnh Hương | Kiến trúc, data flow, đặc tả EFSM `docs/03-fsm-order.md`, bất biến I1–I7 |
| 2314487 | Phanthamala Somsavath | Kịch bản S1–S7, đối chiếu web UI, `docs/04-test-harness.md` |



## 2. Phiên bản được ghim (Phần H)

| Hạng mục | Giá trị |
|---|---|
| nopCommerce | tag `release-4.70.5`, commit `efe27b8278490b94bed317674a101b2f19dfdd8c` |
| Kho nhóm | tag `v1.0-final` <!-- TODO: gắn tag này rồi điền SHA --> |

## 3. Yêu cầu môi trường

- Windows 10/11 x64, RAM 16 GB khuyến nghị
- .NET SDK **8.0.426** (target `net8.0`)
- Microsoft SQL Server (chỉ cần cho web SUT; bộ test tự động dùng SQLite có seed sẵn)
- Git, kết nối internet lần đầu để khôi phục NuGet

## 4. Chạy hệ thống (web SUT, chế độ Local)

```powershell
dotnet restore src\NopCommerce.sln
dotnet build src\NopCommerce.sln
# Cấu hình chuỗi kết nối SQL Server của máy bạn trong appsettings.json (App_Data\appsettings.json)
# Đặt cờ install.completed = true để bỏ qua màn hình cài đặt (FluentMigrator tự tạo 126 bảng + seed)
dotnet run --project src\Presentation\Nop.Web\Nop.Web.csproj
```

Mở `http://localhost:5000`. Ba luồng để kiểm tra bằng tay:

1. Đăng ký, đăng nhập khách hàng.
2. Thêm sản phẩm vào giỏ, checkout.
3. Vào `/admin`, xem đơn hàng, thực hiện ghi nhận thanh toán, giao hàng, hủy đơn.



## 5. Chạy bộ test K02 (Phần F)

Tệp test: `src/Tests/Nop.Tests/Nop.Services.Tests/Orders/OrderLifecycleModelBasedTests.cs`

```powershell
dotnet test src\Tests\Nop.Tests\Nop.Tests.csproj `
  --filter "FullyQualifiedName~OrderLifecycleModelBasedTests" `
  --logger "console;verbosity=detailed" `
  --logger "trx;LogFileName=k02.trx"
```

Kết quả được ghi ra: `k02-trace.csv` (từng bước), `k02-transition-coverage.txt` (các cung chuyển đổi), `k02.trx`.

Kết quả đã ghi nhận (bản báo cáo v14): 11 test case, 9 Passed, 2 Failed; 122 chuỗi, 306 bước, 45 bước lệch mô hình (đều ở sự kiện `Authorize`).

## 6. Tài liệu

| Tệp | Nội dung |
|---|---|
| `docs/02-data-flow.md` | Sơ đồ luồng dữ liệu 5 nghiệp vụ và sơ đồ trạng thái |
| `docs/03-fsm-order.md` | Đặc tả EFSM, bảng chuyển đổi, bất biến |
| `docs/04-test-harness.md` | Hướng dẫn vận hành harness |

## 7. Tái lập trên máy mới

1. Cài .NET SDK 8.0.426.
2. Clone repo, checkout tag `v1.0-final`.
3. Chạy `dotnet restore` và `dotnet build`.
4. Chạy lệnh ở mục 5, mở hai tệp kết quả để đối chiếu.

## 8. Lưu ý

Chỉ chạy trong môi trường học tập nội bộ. Xem `LICENSE.md` của nopCommerce nếu có ý định phân phối lại.
