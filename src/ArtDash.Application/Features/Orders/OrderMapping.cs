using System.Linq.Expressions;
using ArtDash.Shared.Contracts.Orders;
using ArtDash.Shared.Contracts.Payments;

namespace ArtDash.Application.Features.Orders;

internal static class OrderProjections
{
    public static readonly Expression<Func<Order, OrderListItemDto>> ToListItem = o => new OrderListItemDto
    {
        Id = o.Id,
        Number = o.Number,
        CustomerName = o.CustomerName,
        Channel = o.Channel,
        Status = o.Status,
        PaymentTiming = o.PaymentTiming,
        PaymentStatus = o.PaymentStatus,
        PaymentMethod = o.PaymentMethod,
        Total = o.Total,
        AmountPaid = o.AmountPaid,
        ItemsCount = o.Items.Count(),
        District = o.DeliveryAddress.District,
        City = o.DeliveryAddress.City,
        PlacedAt = o.PlacedAt,
        ScheduledDate = o.ScheduledDate,
        DeliveredAt = o.DeliveredAt,
        DueDate = o.DueDate,
        DeliveryId = o.DeliveryId,
        IsRetroactive = o.IsRetroactive
    };
}

internal static class ReceivableQueries
{
    /// <summary>
    /// What is (or was) owed once the goods were handed over: invoiced orders, and orders delivered without being
    /// paid in full (the driver did not collect, a retroactive order still open). A paid one stays when the money
    /// came after the delivery.
    /// </summary>
    public static IQueryable<Order> Receivables(this IQueryable<Order> orders) =>
        orders.Where(o => o.Status != OrderStatus.Cancelled &&
                          (o.PaymentTiming == PaymentTiming.Invoiced ||
                           (o.Status == OrderStatus.Delivered && (o.PaymentStatus != PaymentStatus.Paid || o.PaidAt > o.DeliveredAt))));

    public static IQueryable<Order> OpenReceivables(this IQueryable<Order> orders) =>
        orders.Receivables().Where(o => o.PaymentStatus != PaymentStatus.Paid);
}

internal static class OrderMapper
{
    public static OrderDto ToDto(
        Order order,
        IReadOnlyList<OrderStatusHistory> history,
        IReadOnlyList<OrderPayment> payments,
        IReadOnlyList<PaymentTransaction> transactions,
        string? deliveryNumber,
        StoreCalendar calendar,
        DateTime utcNow,
        OrderVehicleInfo? vehicle = null) => new()
    {
        Id = order.Id,
        Number = order.Number,
        TrackingCode = order.TrackingCode,
        CustomerId = order.CustomerId,
        CustomerName = order.CustomerName,
        CustomerPhone = order.CustomerPhone,
        CustomerDocument = order.CustomerDocument,
        Channel = order.Channel,
        Status = order.Status,
        PaymentTiming = order.PaymentTiming,
        PaymentStatus = order.PaymentStatus,
        PaymentMethod = order.PaymentMethod,
        Subtotal = order.Subtotal,
        DeliveryFee = order.DeliveryFee,
        Discount = order.Discount,
        Total = order.Total,
        AmountPaid = order.AmountPaid,
        Outstanding = order.OutstandingAmount,
        DeliveryAddress = order.DeliveryAddress.ToDto(),
        Notes = order.Notes,
        PlacedAt = order.PlacedAt,
        ScheduledDate = order.ScheduledDate,
        ConfirmedAt = order.ConfirmedAt,
        DeliveredAt = order.DeliveredAt,
        CancelledAt = order.CancelledAt,
        CancellationReason = order.CancellationReason,
        DueDate = order.DueDate,
        PaidAt = order.PaidAt,
        IsOverdue = order.IsOverdue(calendar.Today(utcNow)),
        IsRetroactive = order.IsRetroactive,
        CustomerCanCancel = order.CanBeCancelledByCustomer(calendar.Schedule, calendar.LocalNow(utcNow)),
        CustomerCancelDeadline = order.CustomerCancelDeadline(calendar.Schedule) is { } deadline
            ? calendar.ToUtc(deadline.AddMinutes(1)).AddTicks(-1)
            : null,
        DeliveryId = order.DeliveryId,
        DeliveryNumber = deliveryNumber,
        VehicleId = order.VehicleId,
        VehiclePlate = vehicle?.Plate,
        VehicleName = vehicle?.Name,
        VehicleType = vehicle?.Type,
        VehicleAssignedManually = order.VehicleAssignedManually,
        VehicleLatitude = vehicle?.Latitude,
        VehicleLongitude = vehicle?.Longitude,
        Items = order.Items
            .Select(i => new OrderItemDto(i.ProductId, i.ProductName, i.Sku, i.Unit, i.UnitPrice, i.Quantity, i.Total))
            .ToList(),
        // Steps recorded at the same instant (confirmed and delivered at once) keep the lifecycle order.
        History = history
            .OrderBy(h => h.ChangedAt)
            .ThenBy(h => h.ToStatus)
            .Select(h => new OrderStatusHistoryDto(h.FromStatus, h.ToStatus, h.ChangedAt, h.ChangedBy, h.Note))
            .ToList(),
        Payments = payments
            .OrderBy(p => p.PaidAt)
            .Select(p => new OrderPaymentDto(p.Id, p.Method, p.Amount, p.PaidAt, p.Reference, p.RegisteredBy))
            .ToList(),
        Transactions = transactions
            .OrderByDescending(t => t.CreatedAt)
            .Select(PaymentTransactionMapper.ToDto)
            .ToList()
    };
}

internal sealed record OrderVehicleInfo(string Plate, string? Name, VehicleType Type, double? Latitude, double? Longitude);

internal static class PaymentTransactionMapper
{
    public static PaymentTransactionDto ToDto(PaymentTransaction t) =>
        new(t.Id, t.Provider, t.ProviderPaymentId, t.Method, t.Status, t.StatusDetail, t.Amount, t.Installments, t.CreatedAt, t.ApprovedAt);
}

/// <summary>Loads everything an <see cref="OrderDto"/> needs, in a few small queries.</summary>
internal static class OrderDetailsLoader
{
    public static async Task<OrderDto?> LoadAsync(
        IApplicationDbContext db,
        Expression<Func<Order, bool>> predicate,
        StoreCalendar calendar,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var order = await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(predicate, cancellationToken);

        if (order is null)
        {
            return null;
        }

        var history = await db.OrderStatusHistory.AsNoTracking()
            .Where(h => h.OrderId == order.Id)
            .ToListAsync(cancellationToken);

        var payments = await db.OrderPayments.AsNoTracking()
            .Where(p => p.OrderId == order.Id)
            .ToListAsync(cancellationToken);

        var transactions = await db.PaymentTransactions.AsNoTracking()
            .Where(t => t.OrderId == order.Id)
            .ToListAsync(cancellationToken);

        var run = order.DeliveryId is { } deliveryId
            ? await db.Deliveries.AsNoTracking()
                .Where(d => d.Id == deliveryId)
                .Select(d => new { d.Number, d.Status, d.LastLatitude, d.LastLongitude })
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        var vehicle = order.VehicleId is { } vehicleId
            ? await db.Vehicles.AsNoTracking()
                .Where(v => v.Id == vehicleId)
                .Select(v => new OrderVehicleInfo(v.Plate, v.Name, v.Type, null, null))
                .FirstOrDefaultAsync(cancellationToken)
            : null;

        // While the order is on the road, the vehicle's last position is the origin for directions.
        if (vehicle is not null && run is { Status: DeliveryStatus.InProgress })
        {
            vehicle = vehicle with { Latitude = run.LastLatitude, Longitude = run.LastLongitude };
        }

        return OrderMapper.ToDto(order, history, payments, transactions, run?.Number, calendar, utcNow, vehicle);
    }
}
