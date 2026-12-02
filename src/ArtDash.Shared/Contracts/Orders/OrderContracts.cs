using ArtDash.Shared.Contracts.Common;
using ArtDash.Shared.Contracts.Payments;
using ArtDash.Shared.Enums;

namespace ArtDash.Shared.Contracts.Orders;

public sealed class OrderItemRequest
{
    public Guid ProductId { get; set; }
    public decimal Quantity { get; set; } = 1;

    /// <summary>Retroactive back-office orders only: the price charged at the time (the catalog price otherwise).</summary>
    public decimal? UnitPrice { get; set; }
}

/// <summary>
/// Places an order. Customers use it from the storefront (the customer comes from their account);
/// staff use it from the back office and must say which customer, and may override the fee.
/// </summary>
public sealed class PlaceOrderRequest
{
    public Guid? CustomerId { get; set; }
    public List<OrderItemRequest> Items { get; set; } = [];
    public AddressDto DeliveryAddress { get; set; } = new();
    public PaymentTiming PaymentTiming { get; set; } = PaymentTiming.Prepaid;

    /// <summary>The method the customer intends to use (for on-delivery and invoiced orders).</summary>
    public PaymentMethod? PaymentMethod { get; set; }

    public string? Notes { get; set; }

    /// <summary>
    /// Expected delivery date (store calendar). Required on the storefront, among the store's delivery days; the back
    /// office may pick any date from today on and defaults to the first available one.
    /// </summary>
    public DateOnly? ScheduledDate { get; set; }

    /// <summary>Back office only: replaces the tenant's delivery fee.</summary>
    public decimal? DeliveryFeeOverride { get; set; }

    /// <summary>Back office only.</summary>
    public decimal? Discount { get; set; }

    /// <summary>Back office only: the order was already delivered in the past (recorded afterwards).</summary>
    public RetroactiveOrderRequest? Retroactive { get; set; }
}

/// <summary>
/// An order delivered before it was entered in the system. It is recorded as delivered on that date (reports and
/// loyalty points count it there), paid or still open.
/// </summary>
public sealed class RetroactiveOrderRequest
{
    /// <summary>When it was delivered: the store's wall-clock time (never in the future).</summary>
    public DateTime DeliveredAt { get; set; }

    public string? RecipientName { get; set; }

    /// <summary>The vehicle that delivered it, for the vehicle reports (optional).</summary>
    public Guid? VehicleId { get; set; }

    /// <summary>Invoiced and still open: due date (defaults to the delivery date plus the customer's term).</summary>
    public DateOnly? DueDate { get; set; }

    /// <summary>Money already received for it. Leave empty when the order is still open.</summary>
    public RetroactivePaymentRequest? Payment { get; set; }
}

public sealed class RetroactivePaymentRequest
{
    public PaymentMethod Method { get; set; } = PaymentMethod.Pix;

    /// <summary>Defaults to the order total.</summary>
    public decimal? Amount { get; set; }

    /// <summary>Store wall-clock time; defaults to the delivery time.</summary>
    public DateTime? PaidAt { get; set; }

    public string? Reference { get; set; }
}

/// <summary>Staff records a delivery made outside the driver's app (or on the driver's behalf).</summary>
public sealed class MarkOrderDeliveredRequest
{
    /// <summary>Store wall-clock time; defaults to now. Never in the future nor before the order was placed.</summary>
    public DateTime? DeliveredAt { get; set; }

    public string? RecipientName { get; set; }
    public string? Notes { get; set; }

    /// <summary>Money received at the door, if any (capped at the outstanding amount).</summary>
    public decimal? CollectedAmount { get; set; }

    public PaymentMethod? CollectedMethod { get; set; }
}

public sealed class RescheduleOrderRequest
{
    public DateOnly ScheduledDate { get; set; }
}

public sealed record PlaceOrderResultDto(Guid OrderId, string Number, string TrackingCode, bool RequiresOnlinePayment);

public sealed record OrderListItemDto
{
    public Guid Id { get; init; }
    public string Number { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public OrderChannel Channel { get; init; }
    public OrderStatus Status { get; init; }
    public PaymentTiming PaymentTiming { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public PaymentMethod? PaymentMethod { get; init; }
    public decimal Total { get; init; }
    public decimal AmountPaid { get; init; }
    public int ItemsCount { get; init; }
    public string? District { get; init; }
    public string? City { get; init; }
    public DateTime PlacedAt { get; init; }
    public DateOnly? ScheduledDate { get; init; }
    public DateTime? DeliveredAt { get; init; }
    public DateOnly? DueDate { get; init; }
    public Guid? DeliveryId { get; init; }
    public bool IsRetroactive { get; init; }
}

public sealed record OrderDto
{
    public Guid Id { get; init; }
    public string Number { get; init; } = string.Empty;
    public string TrackingCode { get; init; } = string.Empty;
    public Guid CustomerId { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public string? CustomerPhone { get; init; }
    public string? CustomerDocument { get; init; }
    public OrderChannel Channel { get; init; }
    public OrderStatus Status { get; init; }
    public PaymentTiming PaymentTiming { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public PaymentMethod? PaymentMethod { get; init; }
    public decimal Subtotal { get; init; }
    public decimal DeliveryFee { get; init; }
    public decimal Discount { get; init; }
    public decimal Total { get; init; }
    public decimal AmountPaid { get; init; }
    public decimal Outstanding { get; init; }
    public AddressDto DeliveryAddress { get; init; } = new();
    public string? Notes { get; init; }
    public DateTime PlacedAt { get; init; }

    /// <summary>Expected delivery date (store calendar). Empty on orders placed before the setting existed.</summary>
    public DateOnly? ScheduledDate { get; init; }

    public DateTime? ConfirmedAt { get; init; }
    public DateTime? DeliveredAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public string? CancellationReason { get; init; }
    public DateOnly? DueDate { get; init; }
    public DateTime? PaidAt { get; init; }
    public bool IsOverdue { get; init; }

    /// <summary>Entered after it was delivered (not through the order flow).</summary>
    public bool IsRetroactive { get; init; }

    /// <summary>Whether the customer can still cancel it themselves, and until when (UTC; null: no deadline applies).</summary>
    public bool CustomerCanCancel { get; init; }

    public DateTime? CustomerCancelDeadline { get; init; }
    public Guid? DeliveryId { get; init; }
    public string? DeliveryNumber { get; init; }

    /// <summary>The vehicle whose route the order is on (the run's vehicle once it is on a run).</summary>
    public Guid? VehicleId { get; init; }

    public string? VehiclePlate { get; init; }
    public string? VehicleName { get; init; }
    public VehicleType? VehicleType { get; init; }
    public bool VehicleAssignedManually { get; init; }

    /// <summary>Last position of the vehicle while the order is out for delivery (origin for directions).</summary>
    public double? VehicleLatitude { get; init; }

    public double? VehicleLongitude { get; init; }
    public IReadOnlyList<OrderItemDto> Items { get; init; } = [];
    public IReadOnlyList<OrderStatusHistoryDto> History { get; init; } = [];
    public IReadOnlyList<OrderPaymentDto> Payments { get; init; } = [];
    public IReadOnlyList<PaymentTransactionDto> Transactions { get; init; } = [];
}

public sealed record OrderItemDto(
    Guid ProductId,
    string ProductName,
    string? Sku,
    UnitOfMeasure Unit,
    decimal UnitPrice,
    decimal Quantity,
    decimal Total);

public sealed record OrderStatusHistoryDto(OrderStatus? From, OrderStatus To, DateTime ChangedAt, string? ChangedBy, string? Note);

public sealed record OrderPaymentDto(Guid Id, PaymentMethod Method, decimal Amount, DateTime PaidAt, string? Reference, string? RegisteredBy);

public sealed class OrderQuery
{
    public string? Search { get; set; }
    public OrderStatus? Status { get; set; }
    public PaymentStatus? PaymentStatus { get; set; }
    public PaymentTiming? PaymentTiming { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class ChangeOrderStatusRequest
{
    public OrderStatus Status { get; set; }
    public string? Note { get; set; }
}

public sealed class CancelOrderRequest
{
    public string Reason { get; set; } = string.Empty;
}

public sealed class RegisterPaymentRequest
{
    public PaymentMethod Method { get; set; } = PaymentMethod.Pix;
    public decimal Amount { get; set; }
    public DateTime? PaidAt { get; set; }
    public string? Reference { get; set; }
}

/// <summary>Public tracking view (no personal data beyond what the link holder already knows).</summary>
public sealed record OrderTrackingDto
{
    public string Number { get; init; } = string.Empty;
    public string StoreName { get; init; } = string.Empty;
    public OrderStatus Status { get; init; }
    public DateTime PlacedAt { get; init; }
    public DateTime? DeliveredAt { get; init; }
    public string? DeliveryArea { get; init; }
    public IReadOnlyList<OrderStatusHistoryDto> History { get; init; } = [];
    public string? DriverName { get; init; }
    public string? VehiclePlate { get; init; }
    public VehicleType? VehicleType { get; init; }
    public double? VehicleLatitude { get; init; }
    public double? VehicleLongitude { get; init; }
    public DateTime? VehiclePositionAt { get; init; }
    public double? DestinationLatitude { get; init; }
    public double? DestinationLongitude { get; init; }

    /// <summary>How many deliveries the driver still has to make before this one.</summary>
    public int? StopsBefore { get; init; }
}

public sealed class ReceivableQuery
{
    public string? Search { get; set; }
    public ReceivableFilter Filter { get; set; } = ReceivableFilter.Open;
    public DateTime? DueFrom { get; set; }
    public DateTime? DueTo { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed record ReceivableDto
{
    public Guid OrderId { get; init; }
    public string Number { get; init; } = string.Empty;
    public Guid CustomerId { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public decimal Total { get; init; }
    public decimal AmountPaid { get; init; }
    public decimal Outstanding { get; init; }
    public DateTime PlacedAt { get; init; }
    public PaymentTiming PaymentTiming { get; init; }
    public DateTime? DeliveredAt { get; init; }

    /// <summary>Invoiced orders only; delivered orders paid at the door have none.</summary>
    public DateOnly? DueDate { get; init; }

    public PaymentStatus PaymentStatus { get; init; }
    public bool IsOverdue { get; init; }
    public int DaysOverdue { get; init; }
}

public sealed record ReceivablesDto(PagedResult<ReceivableDto> Page, decimal TotalOpen, decimal TotalOverdue, int OverdueCount);

/// <summary>An order that can be put on a delivery run.</summary>
public sealed record DeliverableOrderDto
{
    public Guid OrderId { get; init; }
    public string Number { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public OrderStatus Status { get; init; }
    public PaymentTiming PaymentTiming { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public decimal Total { get; init; }
    public decimal? TotalWeightKg { get; init; }
    public string? District { get; init; }
    public string? City { get; init; }
    public string? AddressLine { get; init; }
    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public LocationAccuracy? Accuracy { get; init; }
    public DateTime PlacedAt { get; init; }
    public DateOnly? ScheduledDate { get; init; }

    /// <summary>The vehicle whose route the order is on.</summary>
    public Guid? VehicleId { get; init; }

    public bool VehicleAssignedManually { get; init; }
}
