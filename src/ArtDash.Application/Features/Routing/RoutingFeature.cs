using ArtDash.Shared.Contracts.Deliveries;

namespace ArtDash.Application.Features.Routing;

// Routes of the vehicles. Every vehicle has a coverage area (polygon, districts/cities, CEP ranges); an order
// goes to the vehicle with the nearest route and, when routes are equally near, to the one with fewer orders
// (RouteAllocator). Orders are assigned when placed, when their address is located on the map, and on demand
// ("Distribuir pedidos"); staff can always pick the vehicle by hand, and a manual choice is never overridden.

// ---------------------------------------------------------------- Settings (admin)

public sealed record GetRoutingSettingsQuery : IQuery<RoutingSettingsDto>;

internal sealed class GetRoutingSettingsQueryHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : IQueryHandler<GetRoutingSettingsQuery, RoutingSettingsDto>
{
    public async Task<RoutingSettingsDto> Handle(GetRoutingSettingsQuery query, CancellationToken cancellationToken)
    {
        var settings = await RouteAssignment.GetSettingsAsync(db, currentTenant, cancellationToken);
        return new RoutingSettingsDto { AutoAssignOrders = settings.AutoAssignOrders, TieToleranceKm = settings.TieToleranceKm };
    }
}

public sealed record UpdateRoutingSettingsCommand(RoutingSettingsDto Request) : ICommand;

public sealed class UpdateRoutingSettingsCommandValidator : AbstractValidator<UpdateRoutingSettingsCommand>
{
    public UpdateRoutingSettingsCommandValidator() =>
        RuleFor(x => x.Request.TieToleranceKm).InclusiveBetween(0, 50).WithName("Margem de empate");
}

internal sealed class UpdateRoutingSettingsCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : ICommandHandler<UpdateRoutingSettingsCommand>
{
    public async Task<Unit> Handle(UpdateRoutingSettingsCommand command, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken)
            ?? throw new NotFoundException("Empresa", tenantId);

        tenant.Routing = new TenantRoutingSettings
        {
            AutoAssignOrders = command.Request.AutoAssignOrders,
            TieToleranceKm = Math.Round(command.Request.TieToleranceKm, 2)
        };

        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Distribution (staff)

/// <summary>Puts the orders waiting for delivery on the vehicles' routes (only automatic choices are touched).</summary>
public sealed record DistributeOrdersCommand(DistributeOrdersRequest Request) : ICommand<DistributeOrdersResultDto>;

internal sealed class DistributeOrdersCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : ICommandHandler<DistributeOrdersCommand, DistributeOrdersResultDto>
{
    public async Task<DistributeOrdersResultDto> Handle(DistributeOrdersCommand command, CancellationToken cancellationToken)
    {
        var reassign = command.Request.Reassign;
        var settings = await RouteAssignment.GetSettingsAsync(db, currentTenant, cancellationToken);

        var orders = await db.Orders
            .Where(o => o.DeliveryId == null && !o.VehicleAssignedManually && RouteAssignment.WaitingStatuses.Contains(o.Status))
            .WhereIf(!reassign, o => o.VehicleId == null)
            .OrderBy(o => o.PlacedAt)
            .ToListAsync(cancellationToken);

        if (orders.Count == 0)
        {
            return new DistributeOrdersResultDto(0, 0, 0);
        }

        // The orders being distributed do not count on the vehicles they are leaving.
        var routes = await RouteAssignment.LoadRoutesAsync(db, orders.Select(o => o.Id).ToHashSet(), cancellationToken);
        var result = RouteAssignment.AutoAssign(orders, routes, settings.TieToleranceKm);

        await db.SaveChangesAsync(cancellationToken);
        return new DistributeOrdersResultDto(result.Changed, orders.Count - result.Changed - result.WithoutRoute, result.WithoutRoute);
    }
}

// ---------------------------------------------------------------- One order (staff)

/// <summary>Every vehicle as a destination for the order, best first, with the distance to its route.</summary>
public sealed record GetOrderRouteOptionsQuery(Guid OrderId) : IQuery<OrderRouteOptionsDto>;

internal sealed class GetOrderRouteOptionsQueryHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : IQueryHandler<GetOrderRouteOptionsQuery, OrderRouteOptionsDto>
{
    public async Task<OrderRouteOptionsDto> Handle(GetOrderRouteOptionsQuery query, CancellationToken cancellationToken)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == query.OrderId, cancellationToken)
            ?? throw new NotFoundException("Pedido", query.OrderId);

        var settings = await RouteAssignment.GetSettingsAsync(db, currentTenant, cancellationToken);
        var routes = await RouteAssignment.LoadRoutesAsync(db, new HashSet<Guid> { order.Id }, cancellationToken);
        var target = RouteTarget.From(order.DeliveryAddress);

        var best = RouteAllocator.Best(target, RouteAssignment.Automatic(routes).Select(r => r.Candidate), settings.TieToleranceKm);
        var ranked = RouteAllocator.Rank(target, routes.Select(r => r.Candidate), settings.TieToleranceKm);

        var options = ranked
            .Select(fit => RouteAssignment.ToOption(routes.First(r => r.Vehicle.Id == fit.VehicleId).Vehicle, fit, fit.VehicleId == best?.VehicleId))
            .OrderBy(o => o.IsInService ? 0 : 1)
            .ToList();

        return new OrderRouteOptionsDto
        {
            CurrentVehicleId = order.VehicleId,
            AssignedManually = order.VehicleAssignedManually,
            InRun = order.DeliveryId is not null,
            Options = options
        };
    }
}

public sealed record AssignOrderVehicleCommand(Guid OrderId, AssignOrderVehicleRequest Request) : ICommand;

internal sealed class AssignOrderVehicleCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : ICommandHandler<AssignOrderVehicleCommand>
{
    public async Task<Unit> Handle(AssignOrderVehicleCommand command, CancellationToken cancellationToken)
    {
        var order = await db.Orders.FirstOrDefaultAsync(o => o.Id == command.OrderId, cancellationToken)
            ?? throw new NotFoundException("Pedido", command.OrderId);

        if (command.Request.Automatic)
        {
            var settings = await RouteAssignment.GetSettingsAsync(db, currentTenant, cancellationToken);
            var routes = await RouteAssignment.LoadRoutesAsync(db, new HashSet<Guid> { order.Id }, cancellationToken);
            var best = RouteAllocator.Best(
                RouteTarget.From(order.DeliveryAddress),
                RouteAssignment.Automatic(routes).Select(r => r.Candidate),
                settings.TieToleranceKm);

            order.AssignVehicle(best?.VehicleId, manual: false);
        }
        else
        {
            var vehicleId = command.Request.VehicleId
                ?? throw new RequestValidationException(nameof(AssignOrderVehicleRequest.VehicleId), "Selecione o veículo.");
            var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == vehicleId, cancellationToken)
                ?? throw new NotFoundException("Veículo", vehicleId);

            vehicle.EnsureInService();
            order.AssignVehicle(vehicle.Id, manual: true);
        }

        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Stop sequence (staff)

/// <summary>A visiting order for the given orders, from the store (nearest neighbour + 2-opt).</summary>
public sealed record SuggestSequenceQuery(SequenceRequest Request) : IQuery<SequenceSuggestionDto>;

public sealed class SuggestSequenceQueryValidator : AbstractValidator<SuggestSequenceQuery>
{
    public SuggestSequenceQueryValidator() =>
        RuleFor(x => x.Request.OrderIds).NotEmpty().Must(ids => ids.Count <= 200).WithMessage("Informe de 1 a 200 pedidos.");
}

internal sealed class SuggestSequenceQueryHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : IQueryHandler<SuggestSequenceQuery, SequenceSuggestionDto>
{
    public async Task<SequenceSuggestionDto> Handle(SuggestSequenceQuery query, CancellationToken cancellationToken)
    {
        var ids = query.Request.OrderIds.Distinct().ToList();
        var orders = await db.Orders.AsNoTracking()
            .Where(o => ids.Contains(o.Id))
            .Select(o => new { o.Id, o.DeliveryAddress.Latitude, o.DeliveryAddress.Longitude })
            .ToListAsync(cancellationToken);

        var tenantId = currentTenant.RequiredId();
        var store = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new { t.Address.Latitude, t.Address.Longitude })
            .FirstOrDefaultAsync(cancellationToken);

        var start = GeoPoint.From(store?.Latitude, store?.Longitude);
        var stops = ids
            .Select(id => orders.FirstOrDefault(o => o.Id == id))
            .Where(o => o is not null)
            .Select(o => (o!.Id, Point: GeoPoint.From(o.Latitude, o.Longitude)))
            .ToList();

        var sequence = RouteOptimizer.Sequence(start, stops, s => s.Point);
        var distance = RouteOptimizer.PathKm(start, sequence.Where(s => s.Point is not null).Select(s => s.Point!.Value));

        return new SequenceSuggestionDto(
            sequence.Select(s => s.Id).ToList(),
            Math.Round(distance, 1),
            sequence.Count(s => s.Point is null));
    }
}

// ---------------------------------------------------------------- Shared helpers

/// <summary>A vehicle and its route of the moment, as the allocation sees it.</summary>
internal sealed class VehicleRoute(Vehicle vehicle, RouteCandidate candidate)
{
    public Vehicle Vehicle { get; } = vehicle;
    public RouteCandidate Candidate { get; set; } = candidate;
}

internal static class RouteAssignment
{
    /// <summary>Orders on a vehicle's route that still have to be delivered (the tie-breaker counts these).</summary>
    public static readonly OrderStatus[] OpenStatuses =
        [OrderStatus.Confirmed, OrderStatus.Preparing, OrderStatus.ReadyForDelivery, OrderStatus.OutForDelivery];

    /// <summary>Orders that may still change vehicle by the automatic rule (not on a run yet).</summary>
    public static readonly OrderStatus[] WaitingStatuses =
        [OrderStatus.Pending, OrderStatus.Confirmed, OrderStatus.Preparing, OrderStatus.ReadyForDelivery];

    public static async Task<TenantRoutingSettings> GetSettingsAsync(IApplicationDbContext db, ICurrentTenant currentTenant, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        return await db.Tenants.AsNoTracking()
                   .Where(t => t.Id == tenantId)
                   .Select(t => t.Routing)
                   .FirstOrDefaultAsync(cancellationToken)
               ?? new TenantRoutingSettings();
    }

    /// <summary>
    /// Every active vehicle (in service or not) with its coverage, the number of open orders on it and their
    /// positions. Orders in <paramref name="ignoreOrders"/> are left out (they are the ones being placed).
    /// </summary>
    public static async Task<List<VehicleRoute>> LoadRoutesAsync(
        IApplicationDbContext db,
        IReadOnlySet<Guid>? ignoreOrders,
        CancellationToken cancellationToken)
    {
        var vehicles = await db.Vehicles.AsNoTracking()
            .Include(v => v.Driver)
            .Where(v => v.IsActive)
            .OrderBy(v => v.Plate)
            .ToListAsync(cancellationToken);

        var open = await db.Orders.AsNoTracking()
            .Where(o => o.VehicleId != null && OpenStatuses.Contains(o.Status))
            .Select(o => new { o.Id, o.VehicleId, o.DeliveryAddress.Latitude, o.DeliveryAddress.Longitude })
            .ToListAsync(cancellationToken);

        var byVehicle = open
            .Where(o => ignoreOrders is null || !ignoreOrders.Contains(o.Id))
            .GroupBy(o => o.VehicleId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        return vehicles.Select(vehicle =>
        {
            var orders = byVehicle.GetValueOrDefault(vehicle.Id) ?? [];
            var points = orders
                .Select(o => GeoPoint.From(o.Latitude, o.Longitude))
                .Where(p => p is not null)
                .Select(p => p!.Value)
                .ToList();

            return new VehicleRoute(vehicle, RouteCandidate.From(vehicle, points, orders.Count));
        }).ToList();
    }

    /// <summary>The vehicles that receive orders automatically: in service and not spare.</summary>
    public static IEnumerable<VehicleRoute> Automatic(IEnumerable<VehicleRoute> routes) =>
        routes.Where(r => r.Vehicle.IsInService && !r.Vehicle.IsReserve);

    /// <summary>
    /// Applies the rule to each order in turn, adding it to the chosen route before the next one, so a batch
    /// spreads over equally near vehicles instead of piling on the first.
    /// </summary>
    public static (int Changed, int WithoutRoute) AutoAssign(IEnumerable<Order> orders, List<VehicleRoute> routes, double tieToleranceKm)
    {
        var candidates = Automatic(routes).ToList();
        var changed = 0;
        var withoutRoute = 0;

        foreach (var order in orders)
        {
            var target = RouteTarget.From(order.DeliveryAddress);
            var best = RouteAllocator.Best(target, candidates.Select(c => c.Candidate), tieToleranceKm);
            if (best is null)
            {
                withoutRoute++;
                continue;
            }

            if (order.TryAutoAssignVehicle(best.VehicleId))
            {
                changed++;
            }

            if (candidates.FirstOrDefault(c => c.Vehicle.Id == order.VehicleId) is { } route)
            {
                route.Candidate = route.Candidate.WithOrder(target.Point);
            }
        }

        return (changed, withoutRoute);
    }

    /// <summary>Assigns newly placed or newly located orders when the tenant has automatic assignment on.</summary>
    public static async Task AutoAssignIfEnabledAsync(
        IApplicationDbContext db,
        ICurrentTenant currentTenant,
        IReadOnlyCollection<Order> orders,
        CancellationToken cancellationToken)
    {
        var pending = orders.Where(o => o.DeliveryId is null && !o.VehicleAssignedManually && !o.IsFinal).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        var settings = await GetSettingsAsync(db, currentTenant, cancellationToken);
        if (!settings.AutoAssignOrders)
        {
            return;
        }

        var routes = await LoadRoutesAsync(db, pending.Select(o => o.Id).ToHashSet(), cancellationToken);
        AutoAssign(pending, routes, settings.TieToleranceKm);
    }

    public static RouteOptionDto ToOption(Vehicle vehicle, RouteFit fit, bool isBest) => new()
    {
        VehicleId = vehicle.Id,
        Plate = vehicle.Plate,
        Name = vehicle.Name,
        Type = vehicle.Type,
        Model = vehicle.Model,
        Color = vehicle.Color,
        IsReserve = vehicle.IsReserve,
        IsInService = vehicle.IsInService,
        DriverName = vehicle.Driver?.Name,
        DistanceKm = fit.DistanceKm,
        Match = fit.Match,
        OpenOrders = fit.OpenOrders,
        IsBest = isBest
    };
}
