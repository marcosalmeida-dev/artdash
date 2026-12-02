namespace ArtDash.Application.Common.Extensions;

/// <summary>Reads the current tenant's time zone, for "today", due dates and date filters.</summary>
public static class TenantTime
{
    public static async Task<TimeZoneInfo> GetZoneAsync(IApplicationDbContext db, ICurrentTenant currentTenant, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var zoneId = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => t.Store.TimeZoneId)
            .FirstOrDefaultAsync(cancellationToken);

        return TenantClock.Resolve(zoneId);
    }

    public static DateOnly Today(DateTime utcNow, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TenantClock.LocalToday(utcNow, zone));

    /// <summary>First UTC instant of a local calendar date, including midnight clock changes.</summary>
    public static DateTime StartOfDayUtc(DateTime localDate, TimeZoneInfo zone)
    {
        var local = DateTime.SpecifyKind(localDate.Date, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
        {
            // Some zones advance the clock at midnight, so that calendar day starts later.
            // UTC offsets are bounded by fourteen hours. Search actual UTC instants so that
            // historical transition precision and entirely skipped dates are handled as well.
            var earliest = Math.Max(DateTime.MinValue.Ticks, local.Ticks - 14 * TimeSpan.TicksPerHour);
            var latest = Math.Min(DateTime.MaxValue.Ticks, local.Ticks + 14 * TimeSpan.TicksPerHour);
            while (earliest < latest)
            {
                var middle = earliest + (latest - earliest) / 2;
                var mappedDate = TenantClock.ToLocal(new DateTime(middle, DateTimeKind.Utc), zone).Date;
                if (mappedDate < local.Date)
                {
                    earliest = middle + 1;
                }
                else
                {
                    latest = middle;
                }
            }

            return new DateTime(earliest, DateTimeKind.Utc);
        }

        // A repeated midnight belongs to the date twice: include its earlier occurrence too.
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        var utcTicks = Math.Clamp(local.Ticks - offset.Ticks, DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks);
        return new DateTime(utcTicks, DateTimeKind.Utc);
    }

    /// <summary>UTC start of the day after a local calendar date (exclusive upper bound).</summary>
    public static DateTime EndOfDayUtc(DateTime localDate, TimeZoneInfo zone) =>
        StartOfDayUtc(localDate.Date.AddDays(1), zone);

    /// <summary>
    /// A wall-clock time of the store (what the back office's date and time pickers send) as UTC. UTC values pass
    /// through; a time skipped by a clock change moves forward to the first valid one.
    /// </summary>
    public static DateTime ToUtc(DateTime local, TimeZoneInfo zone)
    {
        if (local.Kind == DateTimeKind.Utc)
        {
            return local;
        }

        var wallClock = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        for (var i = 0; i < 8 && zone.IsInvalidTime(wallClock); i++)
        {
            wallClock = wallClock.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(wallClock, zone);
    }

    /// <summary>The store's time zone and delivery calendar, read in one query.</summary>
    public static async Task<StoreCalendar> GetCalendarAsync(IApplicationDbContext db, ICurrentTenant currentTenant, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var store = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new
            {
                t.Store.TimeZoneId,
                t.Store.DeliveryDays,
                t.Store.DeliveryLeadDays,
                t.Store.CustomerCanCancel,
                t.Store.CancelDaysBefore,
                t.Store.CancelUntil
            })
            .FirstOrDefaultAsync(cancellationToken);

        return store is null
            ? new StoreCalendar(TenantClock.Resolve(null), new DeliverySchedule())
            : new StoreCalendar(
                TenantClock.Resolve(store.TimeZoneId),
                new DeliverySchedule
                {
                    Days = store.DeliveryDays,
                    LeadDays = store.DeliveryLeadDays,
                    CustomerCanCancel = store.CustomerCanCancel,
                    CancelDaysBefore = store.CancelDaysBefore,
                    CancelUntil = store.CancelUntil
                });
    }
}

/// <summary>The store's time zone with its delivery calendar: local "now" and "today" for the schedule rules.</summary>
public sealed record StoreCalendar(TimeZoneInfo Zone, DeliverySchedule Schedule)
{
    public DateTime LocalNow(DateTime utcNow) => TenantClock.ToLocal(utcNow, Zone);

    public DateOnly Today(DateTime utcNow) => TenantTime.Today(utcNow, Zone);

    public DateTime ToUtc(DateTime local) => TenantTime.ToUtc(local, Zone);
}
