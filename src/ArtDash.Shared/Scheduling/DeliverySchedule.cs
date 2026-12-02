using ArtDash.Shared.Enums;

namespace ArtDash.Shared.Scheduling;

/// <summary>
/// When a store delivers and until when a customer may cancel: the delivery weekdays, the minimum lead time and
/// the cancellation deadline ("N days before the delivery, until HH:mm"). Shared by the server (rules) and the
/// client (checkout options), so both offer and accept the same dates. Dates and times are the store's wall clock.
/// </summary>
public sealed record DeliverySchedule
{
    public const int MaxLeadDays = 30;
    public const int MaxCancelDaysBefore = 30;

    /// <summary>How far ahead (days from today) a customer may book a delivery.</summary>
    public const int BookingWindowDays = 60;

    /// <summary>Delivery weekdays. None counts as every day, so a store without the setting never blocks orders.</summary>
    public DeliveryWeekdays Days { get; init; } = DeliveryWeekdays.MondayToSaturday;

    /// <summary>The first date a new order can be delivered on is today plus this many days (then the next delivery day).</summary>
    public int LeadDays { get; init; } = 1;

    /// <summary>
    /// The customer may cancel an unpaid order, at any step before it leaves, until the deadline. Off: only while
    /// the store has not confirmed it yet.
    /// </summary>
    public bool CustomerCanCancel { get; init; } = true;

    public int CancelDaysBefore { get; init; } = 1;

    /// <summary>Wall-clock time of the deadline day (inclusive to the minute: 23:59 lasts until midnight).</summary>
    public TimeOnly CancelUntil { get; init; } = new(23, 59);

    public static DeliveryWeekdays Flag(DayOfWeek day) => (DeliveryWeekdays)(1 << (int)day);

    public bool IsDeliveryDay(DateOnly date) => Days == DeliveryWeekdays.None || (Days & Flag(date.DayOfWeek)) != 0;

    /// <summary>The first date a new order can be delivered on.</summary>
    public DateOnly FirstAvailable(DateOnly today)
    {
        var date = today.AddDays(Math.Clamp(LeadDays, 0, MaxLeadDays));
        for (var i = 0; i < 7 && !IsDeliveryDay(date); i++)
        {
            date = date.AddDays(1);
        }

        return date;
    }

    /// <summary>The next <paramref name="count"/> dates a customer can choose, starting at <see cref="FirstAvailable"/>.</summary>
    public IReadOnlyList<DateOnly> Upcoming(DateOnly today, int count)
    {
        var dates = new List<DateOnly>(count);
        var last = today.AddDays(BookingWindowDays);
        for (var date = FirstAvailable(today); date <= last && dates.Count < count; date = date.AddDays(1))
        {
            if (IsDeliveryDay(date))
            {
                dates.Add(date);
            }
        }

        return dates;
    }

    /// <summary>Whether a customer may choose <paramref name="date"/> for a new order today.</summary>
    public bool IsBookable(DateOnly date, DateOnly today) =>
        IsDeliveryDay(date) && date >= FirstAvailable(today) && date <= today.AddDays(BookingWindowDays);

    /// <summary>The last minute (store wall clock) a customer may cancel an order delivered on <paramref name="deliveryDate"/>.</summary>
    public DateTime CancellationDeadline(DateOnly deliveryDate) =>
        deliveryDate.AddDays(-Math.Clamp(CancelDaysBefore, 0, MaxCancelDaysBefore)).ToDateTime(new TimeOnly(CancelUntil.Hour, CancelUntil.Minute));

    public bool IsBeforeCancellationDeadline(DateOnly deliveryDate, DateTime localNow) =>
        localNow < CancellationDeadline(deliveryDate).AddMinutes(1);
}
