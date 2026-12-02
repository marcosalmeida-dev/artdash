using ArtDash.Shared.Enums;

namespace ArtDash.Shared.Contracts.Deliveries;

// Routes of the vehicles: automatic assignment of orders, vehicle replacement on breakdown, stop sequence.

/// <summary>How orders are spread over the vehicles (admin).</summary>
public sealed class RoutingSettingsDto
{
    /// <summary>New orders go to the vehicle with the nearest route as soon as they are placed.</summary>
    public bool AutoAssignOrders { get; set; } = true;

    /// <summary>Routes up to this many km apart count as a tie, which goes to the vehicle with fewer orders.</summary>
    public double TieToleranceKm { get; set; } = 1;
}

public sealed class DistributeOrdersRequest
{
    /// <summary>Also recompute orders that already have a vehicle (only automatic ones; manual choices stay).</summary>
    public bool Reassign { get; set; }
}

/// <param name="WithoutRoute">Orders no route could be compared with (no position and no listed district/CEP).</param>
public sealed record DistributeOrdersResultDto(int Assigned, int Unchanged, int WithoutRoute);

/// <summary>A vehicle as a destination for an order, with how near its route is.</summary>
public sealed record RouteOptionDto
{
    public Guid VehicleId { get; init; }
    public string Plate { get; init; } = string.Empty;
    public string? Name { get; init; }
    public VehicleType Type { get; init; }
    public string? Model { get; init; }
    public string? Color { get; init; }
    public bool IsReserve { get; init; }
    public bool IsInService { get; init; } = true;
    public string? DriverName { get; init; }

    /// <summary>Distance from the order to the route (zero inside the coverage). Null: nothing to compare.</summary>
    public double? DistanceKm { get; init; }

    public RouteMatch Match { get; init; }
    public int OpenOrders { get; init; }

    /// <summary>The vehicle the automatic rule picks.</summary>
    public bool IsBest { get; init; }
}

public sealed record OrderRouteOptionsDto
{
    public Guid? CurrentVehicleId { get; init; }
    public bool AssignedManually { get; init; }

    /// <summary>The order is on a run: its vehicle is the run's (change it on the run).</summary>
    public bool InRun { get; init; }

    public IReadOnlyList<RouteOptionDto> Options { get; init; } = [];
}

public sealed class AssignOrderVehicleRequest
{
    /// <summary>The vehicle chosen by hand (ignored when <see cref="Automatic"/>).</summary>
    public Guid? VehicleId { get; set; }

    /// <summary>Back to the automatic rule (nearest route, fewest orders).</summary>
    public bool Automatic { get; set; }
}

public sealed class SequenceRequest
{
    public List<Guid> OrderIds { get; set; } = [];
}

/// <param name="DistanceKm">Straight-line length of the path from the store through every located stop.</param>
/// <param name="WithoutLocation">Stops without a map position (kept at the end, in the given order).</param>
public sealed record SequenceSuggestionDto(IReadOnlyList<Guid> OrderIds, double DistanceKm, int WithoutLocation);

// ---------------------------------------------------------------- Vehicle replacement (breakdown)

/// <summary>Everything a broken vehicle carries and where it could go.</summary>
public sealed record VehicleTransferPlanDto
{
    public VehicleDto Vehicle { get; init; } = new();

    /// <summary>Planned and in-progress runs of the vehicle.</summary>
    public IReadOnlyList<TransferRunDto> Runs { get; init; } = [];

    /// <summary>Orders on the vehicle's route: in its queue and in its planned runs (not the ones on the road).</summary>
    public IReadOnlyList<TransferOrderDto> Orders { get; init; } = [];

    /// <summary>Vehicles that can take over, best first.</summary>
    public IReadOnlyList<SubstituteOptionDto> Substitutes { get; init; } = [];

    public Guid? SuggestedSubstituteId { get; init; }
}

public sealed record TransferRunDto(
    Guid Id,
    string Number,
    DeliveryStatus Status,
    DateTime ScheduledFor,
    string DriverName,
    int PendingStops,
    int TotalStops);

public sealed record TransferOrderDto
{
    public Guid OrderId { get; init; }
    public string Number { get; init; } = string.Empty;
    public string CustomerName { get; init; } = string.Empty;
    public string? District { get; init; }
    public string? City { get; init; }
    public OrderStatus Status { get; init; }

    /// <summary>The planned run it is on, if any.</summary>
    public Guid? DeliveryId { get; init; }

    public string? DeliveryNumber { get; init; }

    /// <summary>The nearest other route (the per-order suggestion).</summary>
    public Guid? SuggestedVehicleId { get; init; }

    public double? SuggestedDistanceKm { get; init; }
    public RouteMatch SuggestedMatch { get; init; }
}

public sealed record SubstituteOptionDto
{
    public Guid VehicleId { get; init; }
    public string Plate { get; init; } = string.Empty;
    public string? Name { get; init; }
    public VehicleType Type { get; init; }
    public string? Model { get; init; }
    public decimal? CapacityKg { get; init; }
    public bool IsReserve { get; init; }
    public string? DriverName { get; init; }

    /// <summary>Average distance from the broken vehicle's stops to this vehicle's route. Null: unknown.</summary>
    public double? RouteDistanceKm { get; init; }

    public int OpenOrders { get; init; }

    /// <summary>It is on the road with a run of its own.</summary>
    public bool OnRun { get; init; }
}

public sealed class ReplaceVehicleRequest
{
    public string Reason { get; set; } = string.Empty;

    /// <summary>The vehicle leaves service (broken, maintenance) until it is marked back.</summary>
    public bool MarkOutOfService { get; set; } = true;

    /// <summary>Takes over the runs of the vehicle (required when it has any to move).</summary>
    public Guid? SubstituteVehicleId { get; set; }

    /// <summary>Planned runs are undone and their orders spread per <see cref="OrderMoves"/>, instead of moving whole.</summary>
    public bool RedistributePlannedRuns { get; set; }

    /// <summary>Where each order of the vehicle's queue goes. Orders left out go to the nearest other route.</summary>
    public List<OrderMoveRequest> OrderMoves { get; set; } = [];
}

public sealed class OrderMoveRequest
{
    public Guid OrderId { get; set; }

    /// <summary>Null: leave the order without a vehicle.</summary>
    public Guid? VehicleId { get; set; }
}

public sealed record ReplaceVehicleResultDto(int RunsMoved, int RunsCancelled, int OrdersMoved);

public sealed class ChangeDeliveryVehicleRequest
{
    public Guid VehicleId { get; set; }
    public string? Reason { get; set; }
}

public sealed class ChangeDeliveryDriverRequest
{
    public Guid DriverId { get; set; }
}
