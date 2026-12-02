using ArtDash.Domain.Deliveries;
using ArtDash.Domain.Orders;
using ArtDash.Shared.Scheduling;

namespace ArtDash.Domain.Tests;

/// <summary>Delivery calendar, the customer's cancellation deadline and deliveries recorded by staff.</summary>
public sealed class OrderScheduleTests
{
    private static readonly DateTime Now = TestData.Now;

    // 2026-12-05 is a Saturday; 2026-12-07, a Monday.
    private static readonly DateOnly Friday = new(2026, 12, 4);
    private static readonly DateOnly Saturday = new(2026, 12, 5);
    private static readonly DateOnly Monday = new(2026, 12, 7);

    private static readonly DeliverySchedule WeekdaysOnly = new() { Days = DeliveryWeekdays.MondayToFriday, LeadDays = 1 };

    // ------------------------------------------------------------ calendar

    [Fact]
    public void The_first_delivery_date_skips_the_days_the_store_does_not_deliver()
    {
        WeekdaysOnly.FirstAvailable(Friday).ShouldBe(Monday);
        WeekdaysOnly.FirstAvailable(Monday).ShouldBe(Monday.AddDays(1));
        (WeekdaysOnly with { LeadDays = 0 }).FirstAvailable(Friday).ShouldBe(Friday);
    }

    [Fact]
    public void The_customer_chooses_among_the_next_delivery_days()
    {
        var dates = WeekdaysOnly.Upcoming(Friday, 3);

        dates.ShouldBe(new[] { Monday, Monday.AddDays(1), Monday.AddDays(2) });
        WeekdaysOnly.IsBookable(Monday, Friday).ShouldBeTrue();
        WeekdaysOnly.IsBookable(Saturday, Friday).ShouldBeFalse();
        WeekdaysOnly.IsBookable(Friday, Friday).ShouldBeFalse();
        WeekdaysOnly.IsBookable(Friday.AddDays(DeliverySchedule.BookingWindowDays + 3), Friday).ShouldBeFalse();
    }

    [Fact]
    public void A_store_without_delivery_days_delivers_every_day()
    {
        var schedule = new DeliverySchedule { Days = DeliveryWeekdays.None, LeadDays = 1 };

        schedule.FirstAvailable(Friday).ShouldBe(Saturday);
        schedule.IsDeliveryDay(Saturday.AddDays(1)).ShouldBeTrue();
    }

    [Fact]
    public void The_cancellation_deadline_counts_back_from_the_delivery_date_and_lasts_the_whole_minute()
    {
        var schedule = new DeliverySchedule { CancelDaysBefore = 1, CancelUntil = new TimeOnly(23, 59) };

        schedule.CancellationDeadline(Monday).ShouldBe(new DateTime(2026, 12, 6, 23, 59, 0));
        schedule.IsBeforeCancellationDeadline(Monday, new DateTime(2026, 12, 6, 23, 59, 59)).ShouldBeTrue();
        schedule.IsBeforeCancellationDeadline(Monday, new DateTime(2026, 12, 7, 0, 0, 0)).ShouldBeFalse();
    }

    // ------------------------------------------------------------ customer cancellation

    private static Order ScheduledOrder(DateOnly date, PaymentTiming timing = PaymentTiming.OnDelivery)
    {
        var order = TestData.ConfirmedOrder(timing);
        order.ScheduleFor(date);
        return order;
    }

    [Fact]
    public void The_customer_cancels_a_confirmed_unpaid_order_until_the_deadline()
    {
        var schedule = new DeliverySchedule { CancelDaysBefore = 1, CancelUntil = new TimeOnly(23, 59) };
        var order = ScheduledOrder(Monday);
        order.MoveTo(OrderStatus.Preparing, Now, "staff");

        order.CanBeCancelledByCustomer(schedule, new DateTime(2026, 12, 6, 22, 0, 0)).ShouldBeTrue();
        order.CustomerCancelDeadline(schedule).ShouldBe(new DateTime(2026, 12, 6, 23, 59, 0));

        var late = new DateTime(2026, 12, 7, 6, 0, 0);
        order.CanBeCancelledByCustomer(schedule, late).ShouldBeFalse();
        Should.Throw<DomainException>(() => order.EnsureCustomerCanCancel(schedule, late)).Message.ShouldContain("06/12");
    }

    [Fact]
    public void A_paid_order_or_one_on_the_road_is_never_cancelled_by_the_customer()
    {
        var schedule = new DeliverySchedule();
        var early = new DateTime(2026, 12, 1, 8, 0, 0);

        var paid = ScheduledOrder(Monday, PaymentTiming.Prepaid);
        paid.CanBeCancelledByCustomer(schedule, early).ShouldBeFalse();

        var onTheRoad = ScheduledOrder(Monday);
        onTheRoad.MarkOutForDelivery(Guid.NewGuid(), Now, "driver");
        onTheRoad.CanBeCancelledByCustomer(schedule, early).ShouldBeFalse();
    }

    [Fact]
    public void Without_a_deadline_only_a_pending_order_can_be_cancelled_by_the_customer()
    {
        var off = new DeliverySchedule { CustomerCanCancel = false };
        var early = new DateTime(2026, 12, 1, 8, 0, 0);

        var pending = TestData.Order();
        pending.ScheduleFor(Monday);
        pending.CanBeCancelledByCustomer(off, early).ShouldBeTrue();
        pending.CustomerCancelDeadline(off).ShouldBeNull();

        ScheduledOrder(Monday).CanBeCancelledByCustomer(off, early).ShouldBeFalse();

        // Orders from before the calendar have no date: the old rule applies.
        var legacy = TestData.ConfirmedOrder();
        legacy.CanBeCancelledByCustomer(new DeliverySchedule(), early).ShouldBeFalse();
    }

    // ------------------------------------------------------------ delivery recorded by staff

    [Fact]
    public void Staff_records_a_delivery_from_any_step_before_the_road()
    {
        var order = TestData.ConfirmedOrder();
        order.MoveTo(OrderStatus.ReadyForDelivery, Now, "staff");

        order.RecordDelivery(Now.AddHours(2), "staff", "Recebido por Ana");

        order.Status.ShouldBe(OrderStatus.Delivered);
        order.DeliveredAt.ShouldBe(Now.AddHours(2));
        order.StatusHistory.Last().Note.ShouldBe("Recebido por Ana");
    }

    [Fact]
    public void A_pending_order_is_confirmed_on_the_way_but_a_prepaid_one_must_be_paid_first()
    {
        var pending = TestData.Order();
        pending.RecordDelivery(Now.AddHours(1), "staff", null);
        pending.StatusHistory.Select(h => h.ToStatus).ShouldBe(new[] { OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Delivered });
        pending.ConfirmedAt.ShouldBe(Now.AddHours(1));

        var prepaid = TestData.Order(PaymentTiming.Prepaid);
        Should.Throw<DomainException>(() => prepaid.RecordDelivery(Now.AddHours(1), "staff", null));
    }

    [Fact]
    public void A_delivery_cannot_precede_the_order_nor_skip_a_planned_run()
    {
        var order = TestData.ConfirmedOrder();
        Should.Throw<DomainException>(() => order.RecordDelivery(Now.AddMinutes(-1), "staff", null));

        order.AssignToDelivery(Guid.NewGuid());
        Should.Throw<DomainException>(() => order.RecordDelivery(Now.AddHours(1), "staff", null));

        order.UnassignFromDelivery();
        order.RecordDelivery(Now.AddHours(1), "staff", null);
        order.Status.ShouldBe(OrderStatus.Delivered);
    }

    [Fact]
    public void An_order_on_the_road_can_be_delivered_by_staff_for_the_driver()
    {
        var order = TestData.ConfirmedOrder();
        order.MarkOutForDelivery(Guid.NewGuid(), Now, "driver");

        order.RecordDelivery(Now.AddHours(1), "staff", null);

        order.Status.ShouldBe(OrderStatus.Delivered);
        Should.Throw<DomainException>(() => order.RecordDelivery(Now.AddHours(2), "staff", null));
    }

    [Fact]
    public void A_retroactive_order_is_delivered_on_its_past_date()
    {
        var deliveredAt = Now.AddDays(-10);
        var order = Order.Create("000009", TrackingCodeGenerator.New(), TestData.Customer(), OrderChannel.Backoffice,
            PaymentTiming.OnDelivery, PaymentMethod.Cash, TestData.Address(), null, deliveredAt, "staff");
        order.AddItem(Guid.NewGuid(), "Produto", null, UnitOfMeasure.Unit, 30m, 2);
        order.ScheduleFor(DateOnly.FromDateTime(deliveredAt));
        order.EnsureReadyToPlace();

        order.RecordPastDelivery(deliveredAt, "staff", "Pedido retroativo");

        order.IsRetroactive.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Delivered);
        order.PlacedAt.ShouldBe(deliveredAt);
        order.DeliveredAt.ShouldBe(deliveredAt);
        order.PaymentStatus.ShouldBe(PaymentStatus.Pending);
        order.IsFinal.ShouldBeTrue();
    }

    // ------------------------------------------------------------ planned runs

    [Fact]
    public void An_order_comes_off_a_planned_run_and_the_other_stops_close_the_gap()
    {
        var orders = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var run = Delivery.Plan("E00001", TestData.Driver(), TestData.Vehicle(), Now, orders, null);

        run.RemoveStop(orders[0]).ShouldBeTrue();

        run.Stops.OrderBy(s => s.Sequence).Select(s => s.OrderId).ShouldBe([orders[1], orders[2]]);
        run.Stops.Select(s => s.Sequence).Order().ShouldBe(new[] { 1, 2 });
        Should.Throw<DomainException>(() => run.RemoveStop(orders[0]));
    }

    [Fact]
    public void Removing_the_last_stop_says_so_and_a_run_on_the_road_keeps_its_stops()
    {
        var orderId = Guid.NewGuid();
        var single = Delivery.Plan("E00002", TestData.Driver(), TestData.Vehicle(), Now, [orderId], null);
        single.RemoveStop(orderId).ShouldBeFalse();

        var started = Delivery.Plan("E00003", TestData.Driver(), TestData.Vehicle(), Now, [orderId], null);
        started.Start(Now);
        Should.Throw<DomainException>(() => started.RemoveStop(orderId));
    }
}
