using System.Text;
using FluentAssertions;
using Nop.Core;
using Nop.Core.Domain.Orders;
using Nop.Core.Domain.Payments;
using Nop.Core.Domain.Shipping;
using Nop.Services.Orders;
using NUnit.Framework;

namespace Nop.Tests.Nop.Services.Tests.Orders;

/// <summary>
/// K02 – Stateful / Model-Based Testing cho vòng đời đơn hàng (Nhóm 24, R04 + K02).
/// Mô hình FSM nằm ở docs/03-fsm-order.md. Harness sinh mọi chuỗi sự kiện độ dài tối đa 3,
/// chạy trên IOrderProcessingService thật và so sánh với mô hình độc lập (OrderFsmModel).
/// </summary>
[TestFixture]
public class OrderLifecycleModelBasedTests : ServiceTest
{
    #region Fields

    private IOrderService _orderService;
    private IOrderProcessingService _orderProcessingService;
    private OrderSettings _orderSettings;

    /// <summary>Sự kiện đầu vào của mô hình.</summary>
    private enum Ev
    {
        MarkPaid,
        Authorize,
        Cancel,
        /// <summary>Mô phỏng hệ quả của ShipAsync: ShippingStatus = Shipped rồi CheckOrderStatusAsync.</summary>
        Ship,
        /// <summary>Mô phỏng hệ quả của DeliverAsync: ShippingStatus = Delivered rồi CheckOrderStatusAsync.</summary>
        Deliver
    }

    private readonly record struct Snap(OrderStatus Os, PaymentStatus Ps, ShippingStatus Ss)
    {
        public override string ToString() => $"{Os}/{Ps}/{Ss}";
    }

    #endregion

    #region Mô hình FSM (viết độc lập với code của nopCommerce, theo docs/03-fsm-order.md)

    private static class OrderFsmModel
    {
        /// <summary>Quy tắc CheckAndSaveOrderStatusAsync (docs/03 mục 2).</summary>
        public static Snap Check(Snap s, bool completeOrderWhenDelivered)
        {
            var completed = s.Ps == PaymentStatus.Paid &&
                            (s.Ss == ShippingStatus.ShippingNotRequired ||
                             (completeOrderWhenDelivered
                                 ? s.Ss == ShippingStatus.Delivered
                                 : s.Ss is ShippingStatus.Shipped or ShippingStatus.Delivered));

            var os = s.Os;

            if (os is OrderStatus.Cancelled or OrderStatus.Complete)
                return s;

            if (os == OrderStatus.Pending)
            {
                if (s.Ps is PaymentStatus.Authorized or PaymentStatus.Paid)
                    os = OrderStatus.Processing;

                if (s.Ss is ShippingStatus.PartiallyShipped or ShippingStatus.Shipped or ShippingStatus.Delivered)
                    os = OrderStatus.Processing;
            }

            if (completed)
                os = OrderStatus.Complete;

            return s with { Os = os };
        }

        /// <summary>Trả về (trạng thái kế tiếp, thao tác có được phép không). Bị guard chặn thì trạng thái giữ nguyên.</summary>
        public static (Snap Next, bool Allowed) Step(Snap s, Ev e, bool completeOrderWhenDelivered)
        {
            switch (e)
            {
                case Ev.MarkPaid:
                    if (s.Os == OrderStatus.Cancelled ||
                        s.Ps is PaymentStatus.Paid or PaymentStatus.Refunded or PaymentStatus.Voided)
                        return (s, false);
                    return (Check(s with { Ps = PaymentStatus.Paid }, completeOrderWhenDelivered), true);

                case Ev.Authorize:
                    if (s.Os == OrderStatus.Cancelled || s.Ps != PaymentStatus.Pending)
                        return (s, false);
                    return (Check(s with { Ps = PaymentStatus.Authorized }, completeOrderWhenDelivered), true);

                case Ev.Cancel:
                    if (s.Os == OrderStatus.Cancelled)
                        return (s, false);
                    return (s with { Os = OrderStatus.Cancelled }, true);

                case Ev.Ship:
                    return (Check(s with { Ss = ShippingStatus.Shipped }, completeOrderWhenDelivered), true);

                case Ev.Deliver:
                    return (Check(s with { Ss = ShippingStatus.Delivered }, completeOrderWhenDelivered), true);

                default:
                    throw new ArgumentOutOfRangeException(nameof(e));
            }
        }
    }

    #endregion

    #region Setup / helpers

    [OneTimeSetUp]
    public void SetUp()
    {
        _orderService = GetService<IOrderService>();
        _orderProcessingService = GetService<IOrderProcessingService>();
        _orderSettings = GetService<OrderSettings>();
    }

    /// <summary>Lấy một đơn hàng seed sẵn trong CSDL test (không phụ thuộc id cố định).</summary>
    private async Task<Order> GetSeedOrderAsync()
    {
        for (var id = 1; id <= 10; id++)
        {
            var order = await _orderService.GetOrderByIdAsync(id);
            if (order is { Deleted: false })
                return order;
        }

        Assert.Inconclusive("Không tìm thấy đơn hàng seed trong CSDL test.");
        return null;
    }

    private async Task ResetAsync(Order order, Snap s)
    {
        order.OrderStatus = s.Os;
        order.PaymentStatus = s.Ps;
        order.ShippingStatus = s.Ss;
        order.PaidDateUtc = null;
        await _orderService.UpdateOrderAsync(order);
    }

    private static Snap Take(Order o) => new(o.OrderStatus, o.PaymentStatus, o.ShippingStatus);

    /// <summary>Thực thi sự kiện trên SUT thật. Trả về (được phép, thông tin lỗi).</summary>
    private async Task<(bool Allowed, string Error)> ApplyAsync(Order order, Ev e)
    {
        try
        {
            switch (e)
            {
                case Ev.MarkPaid:
                    await _orderProcessingService.MarkOrderAsPaidAsync(order);
                    break;
                case Ev.Authorize:
                    await _orderProcessingService.MarkAsAuthorizedAsync(order);
                    break;
                case Ev.Cancel:
                    await _orderProcessingService.CancelOrderAsync(order, false);
                    break;
                case Ev.Ship:
                    order.ShippingStatus = ShippingStatus.Shipped;
                    await _orderService.UpdateOrderAsync(order);
                    await _orderProcessingService.CheckOrderStatusAsync(order);
                    break;
                case Ev.Deliver:
                    order.ShippingStatus = ShippingStatus.Delivered;
                    await _orderService.UpdateOrderAsync(order);
                    await _orderProcessingService.CheckOrderStatusAsync(order);
                    break;
            }

            return (true, null);
        }
        catch (NopException ex)
        {
            return (false, "NopException: " + ex.Message);
        }
        catch (Exception ex)
        {
            // Lỗi không phải guard của nghiệp vụ (thường là lỗi dữ liệu/thiết lập test): ghi lại để chẩn đoán
            return (false, $"UNEXPECTED {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Loại các chuỗi không thể xảy ra trong thực tế: Ship tối đa 1 lần, Deliver chỉ sau Ship.</summary>
    private static bool IsRealistic(Ev[] seq)
    {
        var ship = Array.IndexOf(seq, Ev.Ship);
        var deliver = Array.IndexOf(seq, Ev.Deliver);
        if (seq.Count(e => e == Ev.Ship) > 1 || seq.Count(e => e == Ev.Deliver) > 1)
            return false;
        return deliver < 0 || (ship >= 0 && ship < deliver);
    }

    private static IEnumerable<Ev[]> GenerateSequences(Ev[] events, int maxLength)
    {
        var current = new List<Ev[]> { Array.Empty<Ev>() };
        for (var len = 1; len <= maxLength; len++)
        {
            var next = new List<Ev[]>();
            foreach (var prefix in current)
                foreach (var e in events)
                    next.Add(prefix.Append(e).ToArray());

            foreach (var seq in next.Where(IsRealistic))
                yield return seq;

            current = next;
        }
    }

    private async Task<Snap> RunScenarioAsync(Snap init, params Ev[] events)
    {
        var order = await GetSeedOrderAsync();
        await ResetAsync(order, init);
        foreach (var e in events)
            await ApplyAsync(order, e);
        return Take(order);
    }

    #endregion

    #region Test 1: guard (không cần ghi CSDL)

    [Test]
    public void K02_Guards_MatchModel_ForAllStateCombinations()
    {
        var order = new Order();
        foreach (var os in Enum.GetValues<OrderStatus>())
        foreach (var ps in Enum.GetValues<PaymentStatus>())
        foreach (var ss in Enum.GetValues<ShippingStatus>())
        {
            order.OrderStatus = os;
            order.PaymentStatus = ps;
            order.ShippingStatus = ss;
            var s = new Snap(os, ps, ss);

            _orderProcessingService.CanCancelOrder(order)
                .Should().Be(OrderFsmModel.Step(s, Ev.Cancel, false).Allowed, $"CanCancelOrder tại {s}");
            _orderProcessingService.CanMarkOrderAsPaid(order)
                .Should().Be(OrderFsmModel.Step(s, Ev.MarkPaid, false).Allowed, $"CanMarkOrderAsPaid tại {s}");
            _orderProcessingService.CanMarkOrderAsAuthorized(order)
                .Should().Be(OrderFsmModel.Step(s, Ev.Authorize, false).Allowed, $"CanMarkOrderAsAuthorized tại {s}");
        }
    }

    #endregion

    #region Test 2: sinh chuỗi và so sánh với mô hình (trọng tâm K02)

    [Test]
    public async Task K02_AllSequencesUpToLength3_MatchFsmModel()
    {
        var seed = await GetSeedOrderAsync();
        var completeWhenDelivered = _orderSettings.CompleteOrderWhenDelivered;

        var mismatches = new List<string>();
        var covered = new HashSet<string>();
        var reached = new HashSet<OrderStatus>();
        var trace = new StringBuilder("init_shipping,sequence,step,event,before,expected_after,actual_after,expected_allowed,actual_allowed,error\n");
        var sequencesRun = 0;

        foreach (var initSs in new[] { ShippingStatus.NotYetShipped, ShippingStatus.ShippingNotRequired })
        {
            var events = initSs == ShippingStatus.NotYetShipped
                ? new[] { Ev.MarkPaid, Ev.Authorize, Ev.Cancel, Ev.Ship, Ev.Deliver }
                : new[] { Ev.MarkPaid, Ev.Authorize, Ev.Cancel };

            foreach (var seq in GenerateSequences(events, 3))
            {
                sequencesRun++;
                var model = new Snap(OrderStatus.Pending, PaymentStatus.Pending, initSs);
                await ResetAsync(seed, model);
                reached.Add(model.Os);
                var seqName = string.Join(">", seq);

                for (var i = 0; i < seq.Length; i++)
                {
                    var (expected, expectedAllowed) = OrderFsmModel.Step(model, seq[i], completeWhenDelivered);
                    var (actualAllowed, error) = await ApplyAsync(seed, seq[i]);
                    var actual = Take(seed);

                    trace.AppendLine($"{initSs},{seqName},{i + 1},{seq[i]},{model},{expected},{actual},{expectedAllowed},{actualAllowed},\"{error?.Replace("\"", "'")}\"");

                    var ok = actualAllowed == expectedAllowed && actual.Equals(expected);
                    if (error != null && error.StartsWith("UNEXPECTED", StringComparison.Ordinal))
                        ok = false;

                    // Bất biến I3: Paid thì PaidDateUtc phải có giá trị
                    if (actual.Ps == PaymentStatus.Paid && !seed.PaidDateUtc.HasValue)
                        ok = false;

                    if (!ok)
                    {
                        mismatches.Add($"[{initSs}] {seqName} bước {i + 1} ({seq[i]}): trước={model}; mong đợi={expected} allowed={expectedAllowed}; thực tế={actual} allowed={actualAllowed} {error}");
                        break;
                    }

                    covered.Add($"{model.Os} --{seq[i]}{(expectedAllowed ? "" : "[blocked]")}--> {actual.Os}");
                    reached.Add(actual.Os);
                    model = expected;
                }
            }
        }

        // Xuất log/metrics cho Phần G của báo cáo
        var dir = TestContext.CurrentContext.WorkDirectory;
        await File.WriteAllTextAsync(Path.Combine(dir, "k02-trace.csv"), trace.ToString());
        await File.WriteAllLinesAsync(Path.Combine(dir, "k02-transition-coverage.txt"), covered.Order());
        TestContext.Out.WriteLine($"[K02] sequences={sequencesRun}; mismatches={mismatches.Count}; distinct transitions covered={covered.Count}; states reached={string.Join(",", reached)}");
        TestContext.Out.WriteLine($"[K02] CompleteOrderWhenDelivered={completeWhenDelivered}");
        TestContext.Out.WriteLine($"[K02] log: {Path.Combine(dir, "k02-trace.csv")}");

        reached.Should().Contain(new[] { OrderStatus.Pending, OrderStatus.Processing, OrderStatus.Complete, OrderStatus.Cancelled },
            "mô hình phải phủ đủ 4 trạng thái (tiêu chí pass của K02)");
        mismatches.Should().BeEmpty("SUT phải khớp mô hình FSM; mọi sai lệch cần phân tích Root Cause:\n" + string.Join("\n", mismatches));
    }

    #endregion

    #region Test 3: các kịch bản có tên S1–S7 (docs/03 mục 7)

    [Test]
    public async Task S1_HappyPath_WithShipping_EndsComplete()
    {
        var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped);
        var final = await RunScenarioAsync(init, Ev.MarkPaid, Ev.Ship, Ev.Deliver);
        final.Os.Should().Be(OrderStatus.Complete);
        final.Ps.Should().Be(PaymentStatus.Paid);
    }

    [Test]
    public async Task S2_CancelEarly_ThenMarkPaid_IsBlocked()
    {
        var order = await GetSeedOrderAsync();
        await ResetAsync(order, new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped));

        await ApplyAsync(order, Ev.Cancel);
        order.OrderStatus.Should().Be(OrderStatus.Cancelled);

        var (allowed, error) = await ApplyAsync(order, Ev.MarkPaid);
        allowed.Should().BeFalse();
        error.Should().Contain("You can't mark this order as paid");
        order.PaymentStatus.Should().Be(PaymentStatus.Pending, "guard chặn thì PaymentStatus không đổi (I2)");
    }

    [Test]
    public async Task S3_CancelAfterPaid_KeepsPaymentStatus()
    {
        var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped);
        var final = await RunScenarioAsync(init, Ev.MarkPaid, Ev.Cancel);
        final.Os.Should().Be(OrderStatus.Cancelled);
        final.Ps.Should().Be(PaymentStatus.Paid, "CancelOrderAsync không tự hoàn tiền (I7)");
    }

    [Test]
    public async Task S4_CancelCompletedOrder_IsAllowedByCode()
    {
        var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped);
        // Với cấu hình mặc định (CompleteOrderWhenDelivered = true) đơn chỉ Complete sau Deliver
        var order = await GetSeedOrderAsync();
        await ResetAsync(order, init);
        foreach (var e in new[] { Ev.MarkPaid, Ev.Ship, Ev.Deliver })
            await ApplyAsync(order, e);
        order.OrderStatus.Should().Be(OrderStatus.Complete, "tiền đề: đơn đã Complete trước khi hủy");

        var (allowed, _) = await ApplyAsync(order, Ev.Cancel);
        allowed.Should().BeTrue("CanCancelOrder chỉ chặn đơn đã Cancelled (T12)");
        order.OrderStatus.Should().Be(OrderStatus.Cancelled);
    }

    [Test]
    public async Task S5_NoShippingRequired_PaidGoesStraightToComplete()
    {
        var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.ShippingNotRequired);
        var final = await RunScenarioAsync(init, Ev.MarkPaid);
        final.Os.Should().Be(OrderStatus.Complete);
    }

    [Test]
    public async Task S6_ShipAsync_Twice_And_DeliverBeforeShip_Throw()
    {
        var order = await GetSeedOrderAsync();

        var alreadyShipped = new Shipment { OrderId = order.Id, ShippedDateUtc = DateTime.UtcNow };
        var ship = () => _orderProcessingService.ShipAsync(alreadyShipped, false);
        await ship.Should().ThrowAsync<Exception>().WithMessage("*already shipped*");

        var notShipped = new Shipment { OrderId = order.Id };
        var deliver = () => _orderProcessingService.DeliverAsync(notShipped, false);
        await deliver.Should().ThrowAsync<Exception>().WithMessage("*not shipped yet*");
    }

    [Test]
    public async Task S7_ShipEventOnCancelledOrder_DoesNotLeaveCancelled()
    {
        var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped);
        var final = await RunScenarioAsync(init, Ev.Cancel, Ev.Ship);
        final.Os.Should().Be(OrderStatus.Cancelled, "CheckOrderStatusAsync không đổi trạng thái Cancelled (I4)");
    }

    #endregion

    #region Test 4: cấu hình biên CompleteOrderWhenDelivered = true

    [Test]
    public async Task K02_CompleteOrderWhenDelivered_True_RequiresDelivered()
    {
        var previous = _orderSettings.CompleteOrderWhenDelivered;
        try
        {
            _orderSettings.CompleteOrderWhenDelivered = true;

            var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped);
            var afterShip = await RunScenarioAsync(init, Ev.MarkPaid, Ev.Ship);
            var afterDeliver = await RunScenarioAsync(init, Ev.MarkPaid, Ev.Ship, Ev.Deliver);

            afterShip.Os.Should().Be(OrderStatus.Processing, "cấu hình true: mới Shipped thì chưa Complete (T08)");
            afterDeliver.Os.Should().Be(OrderStatus.Complete);
        }
        finally
        {
            _orderSettings.CompleteOrderWhenDelivered = previous;
        }
    }

    [Test]
    public async Task K02_CompleteOrderWhenDelivered_False_CompletesWhenShipped()
    {
        var previous = _orderSettings.CompleteOrderWhenDelivered;
        try
        {
            _orderSettings.CompleteOrderWhenDelivered = false;

            var init = new Snap(OrderStatus.Pending, PaymentStatus.Pending, ShippingStatus.NotYetShipped);
            var afterShip = await RunScenarioAsync(init, Ev.MarkPaid, Ev.Ship);

            afterShip.Os.Should().Be(OrderStatus.Complete, "cấu hình false: Shipped là đủ để Complete (T08)");
        }
        finally
        {
            _orderSettings.CompleteOrderWhenDelivered = previous;
        }
    }

    #endregion
}
