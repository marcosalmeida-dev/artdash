using ArtDash.Shared.Contracts.Realtime;

namespace ArtDash.Application.Features.Realtime;

/// <summary>Turns order domain events into live updates for the order board and the tracking pages.</summary>
internal sealed class OrderRealtimeEventHandler(IRealtimeNotifier notifier, TimeProvider clock)
    : IDomainEventHandler<OrderPlacedEvent>,
      IDomainEventHandler<OrderStatusChangedEvent>,
      IDomainEventHandler<OrderPaymentStatusChangedEvent>
{
    public Task Handle(OrderPlacedEvent domainEvent, CancellationToken cancellationToken) =>
        NotifyAsync(domainEvent.Order, cancellationToken);

    public Task Handle(OrderStatusChangedEvent domainEvent, CancellationToken cancellationToken) =>
        NotifyAsync(domainEvent.Order, cancellationToken);

    public Task Handle(OrderPaymentStatusChangedEvent domainEvent, CancellationToken cancellationToken) =>
        NotifyAsync(domainEvent.Order, cancellationToken);

    private Task NotifyAsync(Order order, CancellationToken cancellationToken) =>
        notifier.OrderChangedAsync(
            order.TenantId,
            new OrderChangedMessage(
                order.Id,
                order.Number,
                order.Status,
                order.PaymentStatus,
                order.CustomerName,
                order.Total,
                clock.GetUtcNow().UtcDateTime),
            cancellationToken);
}

internal sealed class DeliveryRealtimeEventHandler(IRealtimeNotifier notifier)
    : IDomainEventHandler<DeliveryStatusChangedEvent>,
      IDomainEventHandler<DeliveryReassignedEvent>
{
    public Task Handle(DeliveryStatusChangedEvent domainEvent, CancellationToken cancellationToken) =>
        NotifyAsync(domainEvent.Delivery, cancellationToken);

    /// <summary>Another vehicle or driver: the live map and the run page reload the run.</summary>
    public Task Handle(DeliveryReassignedEvent domainEvent, CancellationToken cancellationToken) =>
        NotifyAsync(domainEvent.Delivery, cancellationToken);

    private Task NotifyAsync(Delivery delivery, CancellationToken cancellationToken) =>
        notifier.DeliveryChangedAsync(
            delivery.TenantId,
            new DeliveryChangedMessage(delivery.Id, delivery.Number, delivery.Status),
            cancellationToken);
}
