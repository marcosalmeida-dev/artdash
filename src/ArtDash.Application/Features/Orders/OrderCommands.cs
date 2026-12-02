using ArtDash.Application.Features.Customers;
using ArtDash.Application.Features.Routing;
using ArtDash.Shared.Contracts.Orders;

namespace ArtDash.Application.Features.Orders;

// ---------------------------------------------------------------- Place

public sealed record PlaceOrderCommand(PlaceOrderRequest Request, OrderChannel Channel) : ICommand<PlaceOrderResultDto>;

public sealed class PlaceOrderCommandValidator : AbstractValidator<PlaceOrderCommand>
{
    public PlaceOrderCommandValidator()
    {
        RuleFor(x => x.Request.Items).NotEmpty().WithMessage("Adicione pelo menos um item ao pedido.");
        RuleForEach(x => x.Request.Items).ChildRules(item =>
        {
            item.RuleFor(i => i.ProductId).NotEmpty();
            item.RuleFor(i => i.Quantity).GreaterThan(0).LessThanOrEqualTo(100_000).WithName("Quantidade");
            item.RuleFor(i => i.UnitPrice).GreaterThanOrEqualTo(0).LessThanOrEqualTo(1_000_000).WithName("Preço")
                .When(i => i.UnitPrice.HasValue);
        });
        RuleFor(x => x.Request.Items)
            .Must(items => items.All(i => i.UnitPrice is null))
            .When(x => x.Request.Retroactive is null)
            .WithMessage("O preço dos itens só pode ser alterado em pedidos retroativos.");
        RuleFor(x => x.Request.DeliveryAddress).SetValidator(new AddressDtoValidator());
        RuleFor(x => x.Request.PaymentTiming).IsInEnum();
        RuleFor(x => x.Request.PaymentMethod).IsInEnum().When(x => x.Request.PaymentMethod.HasValue);
        RuleFor(x => x.Request.Notes).MaximumLength(1000);
        RuleFor(x => x.Request.CustomerId)
            .NotEmpty().When(x => x.Channel == OrderChannel.Backoffice)
            .WithMessage("Selecione o cliente.");
        RuleFor(x => x.Request.DeliveryFeeOverride).GreaterThanOrEqualTo(0).When(x => x.Request.DeliveryFeeOverride.HasValue);
        RuleFor(x => x.Request.Discount).GreaterThanOrEqualTo(0).When(x => x.Request.Discount.HasValue);

        RuleFor(x => x.Request.Retroactive)
            .Null().When(x => x.Channel != OrderChannel.Backoffice)
            .WithMessage("Pedidos retroativos só podem ser lançados pela equipe.");
        RuleFor(x => x.Request.Retroactive!).ChildRules(retroactive =>
        {
            retroactive.RuleFor(r => r.DeliveredAt).NotEmpty().WithMessage("Informe quando o pedido foi entregue.");
            retroactive.RuleFor(r => r.RecipientName).MaximumLength(150);
            retroactive.RuleFor(r => r.Payment!.Method).IsInEnum().When(r => r.Payment is not null);
            retroactive.RuleFor(r => r.Payment!.Amount).GreaterThan(0).WithName("Valor pago").When(r => r.Payment?.Amount is not null);
            retroactive.RuleFor(r => r.Payment!.Reference).MaximumLength(200).When(r => r.Payment is not null);
        }).When(x => x.Request.Retroactive is not null);
    }
}

internal sealed class PlaceOrderCommandHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    ISequenceGenerator sequences,
    TimeProvider clock)
    : ICommandHandler<PlaceOrderCommand, PlaceOrderResultDto>
{
    public async Task<PlaceOrderResultDto> Handle(PlaceOrderCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var isBackoffice = command.Channel == OrderChannel.Backoffice;
        var retroactive = isBackoffice ? request.Retroactive : null;

        if (isBackoffice && !currentUser.IsStaff())
        {
            throw new ForbiddenAccessException();
        }

        var tenantId = currentTenant.RequiredId();
        var tenant = await db.Tenants.AsNoTracking().FirstAsync(t => t.Id == tenantId, cancellationToken);
        var zone = TenantClock.Resolve(tenant.Store.TimeZoneId);

        var customer = isBackoffice
            ? await db.Customers.AsNoTracking().FirstOrDefaultAsync(c => c.Id == request.CustomerId, cancellationToken)
              ?? throw new NotFoundException("Cliente", request.CustomerId ?? Guid.Empty)
            : await CustomerRules.GetForUserAsync(db, currentUser.RequiredUserId(), tracking: false, cancellationToken);

        EnsurePaymentTimingAllowed(request.PaymentTiming, tenant, customer, isBackoffice);

        var productIds = request.Items.Select(i => i.ProductId).Distinct().ToList();
        var products = await db.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        // A retroactive order may list products that are no longer sold.
        if (productIds.Any(id => !products.TryGetValue(id, out var product) || (!product.IsActive && retroactive is null)))
        {
            throw new DomainException("Um ou mais produtos não estão mais disponíveis. Atualize o carrinho.");
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var today = TenantTime.Today(now, zone);
        var by = currentUser.AuditName();

        DateTime? deliveredAt = null;
        if (retroactive is not null)
        {
            deliveredAt = TenantTime.ToUtc(retroactive.DeliveredAt, zone);
            if (deliveredAt > now)
            {
                throw new RequestValidationException(nameof(RetroactiveOrderRequest.DeliveredAt), "A data da entrega não pode ser no futuro.");
            }
        }

        var scheduledDate = deliveredAt is { } delivered
            ? DateOnly.FromDateTime(TenantClock.ToLocal(delivered, zone))
            : ScheduledDateFor(request.ScheduledDate, tenant.Store.Schedule(), today, isBackoffice);

        // The customer's saved address is often the delivery address: reuse its known map position.
        var deliveryAddress = request.DeliveryAddress.ToDomain();
        if (!deliveryAddress.HasCoordinates && customer.Address.HasCoordinates && deliveryAddress.IsSamePlaceAs(customer.Address))
        {
            deliveryAddress.Latitude = customer.Address.Latitude;
            deliveryAddress.Longitude = customer.Address.Longitude;
            deliveryAddress.Accuracy = customer.Address.Accuracy;
        }

        // Numbers are handed out first: the generator saves, so nothing else may be pending yet.
        var number = await sequences.NextAsync(SequenceNames.Order, cancellationToken);

        var order = Order.Create(
            number.ToString("D6"),
            TrackingCodeGenerator.New(),
            customer,
            command.Channel,
            request.PaymentTiming,
            request.PaymentMethod,
            deliveryAddress,
            request.Notes,
            deliveredAt ?? now,
            by);

        order.ScheduleFor(scheduledDate);

        foreach (var item in request.Items)
        {
            var product = products[item.ProductId];
            var price = retroactive is not null && item.UnitPrice is { } charged ? decimal.Round(charged, 2) : product.Price;
            order.AddItem(product.Id, product.Name, product.Sku, product.Unit, price, item.Quantity);
        }

        var fee = isBackoffice && request.DeliveryFeeOverride is { } overrideFee
            ? overrideFee
            : tenant.Store.DeliveryFeeFor(order.Subtotal);
        order.SetDeliveryFee(fee);

        if (isBackoffice && request.Discount is > 0)
        {
            order.ApplyDiscount(request.Discount.Value);
        }

        // The customer's own minimum, else the store's. Staff orders were agreed with the customer already.
        if (!isBackoffice)
        {
            customer.EnsureMinimumOrder(order.Subtotal, tenant.Store.MinimumOrderAmount);
        }

        if (order.PaymentTiming == PaymentTiming.Invoiced)
        {
            var termDays = customer.PaymentTermDays > 0 ? customer.PaymentTermDays : tenant.Payments.DefaultPaymentTermDays;
            if (retroactive is null)
            {
                var openBalance = await CustomerBalance.OpenInvoicedBalanceAsync(db, customer.Id, cancellationToken);
                customer.EnsureCanInvoice(order.Total, openBalance);
                order.SetDueDate(today.AddDays(termDays));
            }
            else
            {
                // Already delivered: the credit limit cannot undo it, and the term runs from the delivery.
                order.SetDueDate(retroactive.DueDate ?? scheduledDate.AddDays(termDays));
            }
        }

        order.EnsureReadyToPlace();

        if (retroactive is not null)
        {
            await RecordPastDeliveryAsync(order, retroactive, deliveredAt!.Value, zone, now, by, cancellationToken);
        }
        else
        {
            // Staff-entered post-paid orders were agreed with the customer already.
            if (isBackoffice && order.PaymentTiming != PaymentTiming.Prepaid)
            {
                order.Confirm(now, by);
            }

            // On the nearest route right away (addresses without a position get one from the geocoding worker,
            // which then assigns them again).
            await RouteAssignment.AutoAssignIfEnabledAsync(db, currentTenant, [order], cancellationToken);
        }

        db.Orders.Add(order);
        await db.SaveChangesAsync(cancellationToken);

        return new PlaceOrderResultDto(
            order.Id,
            order.Number,
            order.TrackingCode,
            order.PaymentTiming == PaymentTiming.Prepaid && order.PaymentStatus != PaymentStatus.Paid);
    }

    /// <summary>
    /// The customer picks one of the store's delivery days (the first available one when they send none); staff may
    /// agree any day with the customer, but not a past one.
    /// </summary>
    private static DateOnly ScheduledDateFor(DateOnly? requested, DeliverySchedule schedule, DateOnly today, bool isBackoffice)
    {
        if (requested is not { } date)
        {
            return schedule.FirstAvailable(today);
        }

        if (isBackoffice ? date < today : !schedule.IsBookable(date, today))
        {
            throw new RequestValidationException(nameof(PlaceOrderRequest.ScheduledDate),
                isBackoffice ? "A data de entrega não pode ser no passado." : $"Não há entrega em {date:dd/MM/yyyy}. Escolha outra data.");
        }

        return date;
    }

    /// <summary>
    /// A delivery that already happened: the vehicle that made it, the money already received (if any), then
    /// confirmed and delivered on that date, off any route.
    /// </summary>
    private async Task RecordPastDeliveryAsync(
        Order order, RetroactiveOrderRequest retroactive, DateTime deliveredAt, TimeZoneInfo zone, DateTime now, string? by,
        CancellationToken cancellationToken)
    {
        if (retroactive.VehicleId is { } vehicleId)
        {
            if (!await db.Vehicles.AnyAsync(v => v.Id == vehicleId, cancellationToken))
            {
                throw new NotFoundException("Veículo", vehicleId);
            }

            order.AssignVehicle(vehicleId, manual: true);
        }

        if (retroactive.Payment is { } payment && order.Total > 0)
        {
            var amount = payment.Amount ?? order.Total;
            if (amount > order.Total + 0.009m)
            {
                throw new RequestValidationException(nameof(RetroactivePaymentRequest.Amount),
                    $"O valor pago é maior que o total do pedido ({order.Total:C}).");
            }

            var paidAt = payment.PaidAt is { } local ? TenantTime.ToUtc(local, zone) : deliveredAt;
            order.RegisterPayment(payment.Method, Math.Min(amount, order.Total), paidAt > now ? now : paidAt,
                payment.Reference.NullIfWhiteSpace() ?? "Lançamento retroativo", by);
        }

        var recipient = retroactive.RecipientName.NullIfWhiteSpace();
        order.RecordPastDelivery(deliveredAt, by, recipient is null ? "Pedido retroativo" : $"Pedido retroativo · recebido por {recipient}");
    }

    private static void EnsurePaymentTimingAllowed(PaymentTiming timing, Tenant tenant, Customer customer, bool isBackoffice)
    {
        switch (timing)
        {
            case PaymentTiming.Prepaid when !isBackoffice && !tenant.Payments.IsOnlinePaymentConfigured:
                throw new DomainException("O pagamento online não está disponível nesta loja.");

            case PaymentTiming.OnDelivery when !isBackoffice && !tenant.Payments.PayOnDeliveryEnabled:
                throw new DomainException("Esta loja não aceita pagamento na entrega.");

            case PaymentTiming.Invoiced when !isBackoffice && !tenant.Payments.InvoicingEnabled:
                throw new DomainException("Esta loja não trabalha com pedidos faturados.");

            case PaymentTiming.Invoiced when !customer.AllowInvoicing:
                throw new DomainException("Este cliente não está habilitado para pedidos faturados.");
        }
    }
}

// ---------------------------------------------------------------- Delivery address (staff)

/// <summary>
/// Corrects the delivery address or only its pin (dragged on the map). Without a pin the address is located
/// again; the order then moves to the nearest route unless a person chose its vehicle. The customer's saved
/// address learns the position when it is the same place.
/// </summary>
public sealed record UpdateOrderAddressCommand(Guid Id, AddressDto Address) : ICommand;

public sealed class UpdateOrderAddressCommandValidator : AbstractValidator<UpdateOrderAddressCommand>
{
    public UpdateOrderAddressCommandValidator() => RuleFor(x => x.Address).SetValidator(new AddressDtoValidator());
}

internal sealed class UpdateOrderAddressCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant, IGeocoder geocoder)
    : ICommandHandler<UpdateOrderAddressCommand>
{
    public async Task<Unit> Handle(UpdateOrderAddressCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        var address = command.Address.ToDomain();
        if (!address.HasCoordinates && await geocoder.GeocodeAsync(address, cancellationToken) is { } match)
        {
            address.SetLocation(match.Point, match.Accuracy);
        }

        order.ChangeDeliveryAddress(address);

        if (address.HasCoordinates)
        {
            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == order.CustomerId, cancellationToken);
            if (customer is not null && customer.Address.IsSamePlaceAs(address) &&
                (!customer.Address.HasCoordinates || address.Accuracy == LocationAccuracy.Manual))
            {
                var saved = customer.Address.Clone();
                saved.SetLocation(new GeoPoint(address.Latitude!.Value, address.Longitude!.Value), address.Accuracy ?? LocationAccuracy.Exact);
                customer.Address = saved;
            }
        }

        await RouteAssignment.AutoAssignIfEnabledAsync(db, currentTenant, [order], cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Status changes (staff)

public sealed record ChangeOrderStatusCommand(Guid Id, OrderStatus Status, string? Note) : ICommand;

public sealed class ChangeOrderStatusCommandValidator : AbstractValidator<ChangeOrderStatusCommand>
{
    public ChangeOrderStatusCommandValidator()
    {
        RuleFor(x => x.Status).IsInEnum();
        RuleFor(x => x.Note).MaximumLength(500);
    }
}

internal sealed class ChangeOrderStatusCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<ChangeOrderStatusCommand>
{
    public async Task<Unit> Handle(ChangeOrderStatusCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        order.MoveTo(command.Status, clock.GetUtcNow().UtcDateTime, currentUser.AuditName(), command.Note.NullIfWhiteSpace());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

public sealed record CancelOrderCommand(Guid Id, string Reason) : ICommand;

public sealed class CancelOrderCommandValidator : AbstractValidator<CancelOrderCommand>
{
    public CancelOrderCommandValidator() => RuleFor(x => x.Reason).NotEmpty().WithName("Motivo").MaximumLength(500);
}

/// <summary>Staff cancels an order that has not left yet; it comes off the planned run it was on.</summary>
internal sealed class CancelOrderCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<CancelOrderCommand>
{
    public async Task<Unit> Handle(CancelOrderCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        var now = clock.GetUtcNow().UtcDateTime;
        await PlannedRuns.TakeOffAsync(db, order, now, cancellationToken);
        order.Cancel(command.Reason, now, currentUser.AuditName());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>
/// A customer cancels their own unpaid order before it leaves: until the store's deadline (N days before the
/// delivery date, at a set time) or, when the store has none, while it is still pending.
/// </summary>
public sealed record CancelMyOrderCommand(Guid Id) : ICommand;

internal sealed class CancelMyOrderCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, ICurrentTenant currentTenant, TimeProvider clock)
    : ICommandHandler<CancelMyOrderCommand>
{
    public async Task<Unit> Handle(CancelMyOrderCommand command, CancellationToken cancellationToken)
    {
        var customer = await CustomerRules.GetForUserAsync(db, currentUser.RequiredUserId(), tracking: false, cancellationToken);
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id && o.CustomerId == customer.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        var calendar = await TenantTime.GetCalendarAsync(db, currentTenant, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        order.EnsureCustomerCanCancel(calendar.Schedule, calendar.LocalNow(now));

        await PlannedRuns.TakeOffAsync(db, order, now, cancellationToken);
        order.Cancel("Cancelado pelo cliente", now, currentUser.AuditName());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Delivery recorded by staff

/// <summary>
/// Staff marks the order delivered: a delivery made without the driver's app, or on the driver's behalf. On a run
/// in progress the order's stop is completed (and the run finished when it was the last one); a run that has not
/// left loses the order. Money received at the door can be recorded at the same time.
/// </summary>
public sealed record MarkOrderDeliveredCommand(Guid Id, MarkOrderDeliveredRequest Request) : ICommand;

public sealed class MarkOrderDeliveredCommandValidator : AbstractValidator<MarkOrderDeliveredCommand>
{
    public MarkOrderDeliveredCommandValidator()
    {
        RuleFor(x => x.Request.RecipientName).MaximumLength(150);
        RuleFor(x => x.Request.Notes).MaximumLength(300);
        RuleFor(x => x.Request.CollectedAmount).GreaterThan(0).WithName("Valor recebido").When(x => x.Request.CollectedAmount.HasValue);
        RuleFor(x => x.Request.CollectedMethod).NotNull()
            .When(x => x.Request.CollectedAmount is > 0)
            .WithMessage("Informe a forma de pagamento recebida.");
        RuleFor(x => x.Request.CollectedMethod).IsInEnum().When(x => x.Request.CollectedMethod.HasValue);
    }
}

internal sealed class MarkOrderDeliveredCommandHandler(
    IApplicationDbContext db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider clock)
    : ICommandHandler<MarkOrderDeliveredCommand>
{
    public async Task<Unit> Handle(MarkOrderDeliveredCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        var request = command.Request;
        var now = clock.GetUtcNow().UtcDateTime;
        var deliveredAt = now;
        if (request.DeliveredAt is { } local)
        {
            deliveredAt = TenantTime.ToUtc(local, await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken));
            if (deliveredAt > now.AddMinutes(1))
            {
                throw new RequestValidationException(nameof(MarkOrderDeliveredRequest.DeliveredAt), "A data da entrega não pode ser no futuro.");
            }

            deliveredAt = deliveredAt > now ? now : deliveredAt;
        }

        var by = currentUser.AuditName();
        var recipient = request.RecipientName.NullIfWhiteSpace();
        var notes = request.Notes.NullIfWhiteSpace();

        if (order.DeliveryId is { } runId)
        {
            var run = await db.Deliveries.Include(d => d.Stops).FirstOrDefaultAsync(d => d.Id == runId, cancellationToken)
                ?? throw new NotFoundException("Entrega", runId);

            if (run.Status == DeliveryStatus.InProgress)
            {
                var stop = run.Stops.FirstOrDefault(s => s.OrderId == order.Id && s.Status == DeliveryStopStatus.Pending)
                    ?? throw new DomainException($"A parada do pedido {order.Number} já foi encerrada na rota {run.Number}.");
                run.CompleteStop(stop.Id, deliveredAt, recipient, notes);
                if (!run.HasPendingStops)
                {
                    run.Finish(now);
                }
            }
            else
            {
                PlannedRuns.TakeOff(run, order, now);
            }
        }

        if (request.CollectedAmount is > 0 && request.CollectedMethod is { } method && order.OutstandingAmount > 0)
        {
            order.RegisterPayment(method, Math.Min(request.CollectedAmount.Value, order.OutstandingAmount), deliveredAt, "Recebido na entrega", by);
        }

        var note = string.Join(" · ", new[] { recipient is null ? null : $"Recebido por {recipient}", notes }.Where(s => s is not null));
        order.RecordDelivery(deliveredAt, by, note.Length == 0 ? null : note);

        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Delivery date and run (staff)

/// <summary>Moves the expected delivery date (the customer's cancellation deadline moves with it).</summary>
public sealed record RescheduleOrderCommand(Guid Id, DateOnly ScheduledDate) : ICommand;

internal sealed class RescheduleOrderCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant, TimeProvider clock)
    : ICommandHandler<RescheduleOrderCommand>
{
    public async Task<Unit> Handle(RescheduleOrderCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        var zone = await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken);
        if (command.ScheduledDate < TenantTime.Today(clock.GetUtcNow().UtcDateTime, zone))
        {
            throw new RequestValidationException(nameof(RescheduleOrderRequest.ScheduledDate), "A data de entrega não pode ser no passado.");
        }

        order.ScheduleFor(command.ScheduledDate);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>Takes the order off the run planned for it (the run is cancelled when no order is left on it).</summary>
public sealed record RemoveOrderFromRunCommand(Guid Id) : ICommand;

internal sealed class RemoveOrderFromRunCommandHandler(IApplicationDbContext db, TimeProvider clock) : ICommandHandler<RemoveOrderFromRunCommand>
{
    public async Task<Unit> Handle(RemoveOrderFromRunCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        if (order.DeliveryId is null)
        {
            throw new DomainException($"O pedido {order.Number} não está em nenhuma rota.");
        }

        if (order.Status == OrderStatus.OutForDelivery)
        {
            throw new DomainException($"O pedido {order.Number} já saiu para entrega.");
        }

        await PlannedRuns.TakeOffAsync(db, order, clock.GetUtcNow().UtcDateTime, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>Takes orders off runs that have not left yet; a run left without any order is cancelled.</summary>
internal static class PlannedRuns
{
    private const string EmptyRunReason = "Todos os pedidos foram retirados da rota.";

    /// <summary>No-op for an order on no run, or already on the road (the caller's own rule refuses that one).</summary>
    public static async Task TakeOffAsync(IApplicationDbContext db, Order order, DateTime now, CancellationToken cancellationToken)
    {
        if (order.DeliveryId is not { } runId || order.Status == OrderStatus.OutForDelivery)
        {
            return;
        }

        var run = await db.Deliveries.Include(d => d.Stops).FirstOrDefaultAsync(d => d.Id == runId, cancellationToken)
            ?? throw new NotFoundException("Entrega", runId);
        TakeOff(run, order, now);
    }

    public static void TakeOff(Delivery run, Order order, DateTime now)
    {
        if (!run.RemoveStop(order.Id))
        {
            run.Cancel(EmptyRunReason, now);
        }

        order.UnassignFromDelivery();
    }
}

// ---------------------------------------------------------------- Manual payment (staff)

public sealed record RegisterOrderPaymentCommand(Guid Id, RegisterPaymentRequest Request) : ICommand;

public sealed class RegisterOrderPaymentCommandValidator : AbstractValidator<RegisterOrderPaymentCommand>
{
    public RegisterOrderPaymentCommandValidator()
    {
        RuleFor(x => x.Request.Method).IsInEnum();
        RuleFor(x => x.Request.Amount).GreaterThan(0).WithName("Valor");
        RuleFor(x => x.Request.Reference).MaximumLength(200);
    }
}

internal sealed class RegisterOrderPaymentCommandHandler(
    IApplicationDbContext db,
    ICurrentUser currentUser,
    ICurrentTenant currentTenant,
    TimeProvider clock)
    : ICommandHandler<RegisterOrderPaymentCommand>
{
    public async Task<Unit> Handle(RegisterOrderPaymentCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.Id);

        var request = command.Request;
        if (request.Amount > order.OutstandingAmount + 0.009m)
        {
            throw new DomainException($"O valor informado é maior que o saldo em aberto ({order.OutstandingAmount:C}).");
        }

        var now = clock.GetUtcNow().UtcDateTime;

        // The back office sends the store's wall-clock time (a date picker); UTC values pass through.
        var paidAt = now;
        if (request.PaidAt is { } date)
        {
            paidAt = date.Kind == DateTimeKind.Utc
                ? date
                : TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(date, DateTimeKind.Unspecified),
                    await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken));
        }

        order.RegisterPayment(request.Method, request.Amount, paidAt > now ? now : paidAt, request.Reference.NullIfWhiteSpace(), currentUser.AuditName());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}
