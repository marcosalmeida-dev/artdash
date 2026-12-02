namespace ArtDash.Domain.Deliveries;

/// <summary>Where an order goes: its map position (when known) and the address parts the coverage lists use.</summary>
public sealed record RouteTarget(GeoPoint? Point, string? District, string? City, string? ZipCode)
{
    public static RouteTarget From(Address address) =>
        new(GeoPoint.From(address), address.District, address.City, address.ZipCode);
}

/// <summary>A vehicle competing for an order: its coverage and what it already carries.</summary>
/// <param name="RoutePoints">Positions of the open orders already on the vehicle (its route of the moment).</param>
/// <param name="OpenOrders">Orders on the vehicle not yet delivered or cancelled (the tie-breaker).</param>
public sealed record RouteCandidate(
    Guid VehicleId,
    IReadOnlyList<GeoPoint> Area,
    IReadOnlyList<string> Districts,
    IReadOnlyList<ZipRange> ZipRanges,
    IReadOnlyList<GeoPoint> RoutePoints,
    int OpenOrders,
    bool IsReserve = false)
{
    public static RouteCandidate From(Vehicle vehicle, IReadOnlyList<GeoPoint> routePoints, int openOrders) =>
        new(vehicle.Id, vehicle.CoverageArea, vehicle.CoverageDistricts, vehicle.ParsedZipRanges(), routePoints, openOrders, vehicle.IsReserve);

    /// <summary>The same vehicle after taking one more order at <paramref name="point"/>.</summary>
    public RouteCandidate WithOrder(GeoPoint? point) =>
        this with
        {
            OpenOrders = OpenOrders + 1,
            RoutePoints = point is { } p ? [.. RoutePoints, p] : RoutePoints
        };
}

/// <summary>How well an order fits a vehicle. <see cref="DistanceKm"/> is null when there is nothing to compare.</summary>
public sealed record RouteFit(Guid VehicleId, double? DistanceKm, RouteMatch Match, int OpenOrders, bool IsReserve)
{
    public bool IsKnown => DistanceKm is not null;
}

/// <summary>
/// Picks the vehicle for an order: the nearest route wins (inside the coverage area, a listed district/city or
/// CEP range counts as distance zero; otherwise the distance to the area's edge or to the stops the vehicle
/// already has). Routes that are equally near — within the tie tolerance of the nearest — are a tie, and the
/// tie goes to the vehicle with fewer orders to deliver.
/// </summary>
public static class RouteAllocator
{
    public const double DefaultTieToleranceKm = 1;
    private const double Epsilon = 1e-9;

    public static RouteFit Fit(RouteTarget target, RouteCandidate candidate)
    {
        if (target.ZipCode is { Length: > 0 } zip && candidate.ZipRanges.Any(r => r.Contains(zip)))
        {
            return new RouteFit(candidate.VehicleId, 0, RouteMatch.ZipRange, candidate.OpenOrders, candidate.IsReserve);
        }

        if (candidate.Districts.Any(d => TextMatch.SameName(d, target.District) || TextMatch.SameName(d, target.City)))
        {
            return new RouteFit(candidate.VehicleId, 0, RouteMatch.District, candidate.OpenOrders, candidate.IsReserve);
        }

        double? best = null;
        var match = RouteMatch.None;

        if (target.Point is { } point)
        {
            if (candidate.Area.Count >= 3 && GeoMath.DistanceToPolygonKm(point, candidate.Area) is { } toArea)
            {
                best = toArea;
                match = toArea <= Epsilon ? RouteMatch.InsideArea : RouteMatch.NearArea;
            }

            if (GeoMath.DistanceToNearestKm(point, candidate.RoutePoints) is { } toRoute && (best is null || toRoute < best))
            {
                best = toRoute;
                match = RouteMatch.NearRoute;
            }
        }

        return new RouteFit(candidate.VehicleId, best is null ? null : Math.Round(best.Value, 3), match, candidate.OpenOrders, candidate.IsReserve);
    }

    /// <summary>
    /// Every candidate, best first: the tie group around the nearest route (fewest orders first), then the other
    /// known distances (nearest first), then the vehicles that could not be compared.
    /// </summary>
    public static IReadOnlyList<RouteFit> Rank(RouteTarget target, IEnumerable<RouteCandidate> candidates, double tieToleranceKm = DefaultTieToleranceKm)
    {
        var fits = candidates.Select(c => Fit(target, c)).ToList();
        var known = fits.Where(f => f.IsKnown).ToList();
        var unknown = fits.Where(f => !f.IsKnown).OrderBy(f => f.OpenOrders).ThenBy(f => f.IsReserve);

        if (known.Count == 0)
        {
            return unknown.ToList();
        }

        var limit = known.Min(f => f.DistanceKm!.Value) + Math.Max(0, tieToleranceKm) + Epsilon;
        var tied = known.Where(f => f.DistanceKm <= limit)
            .OrderBy(f => f.OpenOrders)
            .ThenBy(f => f.DistanceKm)
            .ThenBy(f => f.IsReserve)
            .ToList();
        var others = known.Where(f => f.DistanceKm > limit)
            .OrderBy(f => f.DistanceKm)
            .ThenBy(f => f.OpenOrders);

        return [.. tied, .. others, .. unknown];
    }

    /// <summary>The vehicle the order should go to, or null when no route can be compared with it.</summary>
    public static RouteFit? Best(RouteTarget target, IEnumerable<RouteCandidate> candidates, double tieToleranceKm = DefaultTieToleranceKm) =>
        Rank(target, candidates, tieToleranceKm).FirstOrDefault(f => f.IsKnown);

    /// <summary>
    /// Whether the rule could have chosen this vehicle: its route is in the tie group around the nearest one.
    /// A move there is the rule's own choice, not a staff preference that must stick.
    /// </summary>
    public static bool IsAmongNearest(
        RouteTarget target, IEnumerable<RouteCandidate> candidates, Guid vehicleId, double tieToleranceKm = DefaultTieToleranceKm)
    {
        var known = candidates.Select(c => Fit(target, c)).Where(f => f.IsKnown).ToList();
        if (known.Count == 0)
        {
            return false;
        }

        var limit = known.Min(f => f.DistanceKm!.Value) + Math.Max(0, tieToleranceKm) + Epsilon;
        return known.Any(f => f.VehicleId == vehicleId && f.DistanceKm <= limit);
    }

    /// <summary>
    /// How near one route is to another (vehicle substitution): the average distance from the stops being moved
    /// to the candidate's route. Null when none of the stops has a position or the candidate has nothing to compare.
    /// </summary>
    public static double? AverageDistanceKm(IReadOnlyCollection<RouteTarget> stops, RouteCandidate candidate)
    {
        var distances = stops.Select(s => Fit(s, candidate).DistanceKm).Where(d => d is not null).ToList();
        return distances.Count == 0 ? null : Math.Round(distances.Average(d => d!.Value), 3);
    }
}

/// <summary>
/// Visiting order for the stops of a run: nearest neighbour from the starting point (the depot), improved with
/// 2-opt. Straight-line distances, so it is a good suggestion rather than the road-optimal route. Stops without
/// a position keep their relative order at the end.
/// </summary>
public static class RouteOptimizer
{
    public static IReadOnlyList<T> Sequence<T>(GeoPoint? start, IReadOnlyList<T> stops, Func<T, GeoPoint?> positionOf)
    {
        var located = stops.Where(s => positionOf(s) is not null).ToList();
        var unlocated = stops.Where(s => positionOf(s) is null).ToList();

        if (located.Count <= 1)
        {
            return [.. located, .. unlocated];
        }

        var points = located.Select(s => positionOf(s)!.Value).ToList();

        // Nearest neighbour.
        var order = new List<int>(located.Count);
        var visited = new bool[located.Count];
        var current = start ?? points[0];
        for (var step = 0; step < located.Count; step++)
        {
            var next = -1;
            var nextDistance = double.MaxValue;
            for (var i = 0; i < located.Count; i++)
            {
                if (visited[i])
                {
                    continue;
                }

                var distance = GeoMath.DistanceKm(current, points[i]);
                if (distance < nextDistance)
                {
                    next = i;
                    nextDistance = distance;
                }
            }

            visited[next] = true;
            order.Add(next);
            current = points[next];
        }

        // 2-opt on the open path that starts at the depot.
        var improved = true;
        for (var pass = 0; improved && pass < 50; pass++)
        {
            improved = false;
            for (var i = 0; i < order.Count - 1; i++)
            {
                var before = i == 0 ? start : points[order[i - 1]];
                for (var k = i + 1; k < order.Count; k++)
                {
                    var after = k == order.Count - 1 ? (GeoPoint?)null : points[order[k + 1]];
                    var oldCost = Leg(before, points[order[i]]) + Leg(points[order[k]], after);
                    var newCost = Leg(before, points[order[k]]) + Leg(points[order[i]], after);
                    if (newCost + 1e-9 < oldCost)
                    {
                        order.Reverse(i, k - i + 1);
                        improved = true;
                    }
                }
            }
        }

        return [.. order.Select(i => located[i]), .. unlocated];
    }

    /// <summary>Straight-line length of a path, starting at <paramref name="start"/> when given.</summary>
    public static double PathKm(GeoPoint? start, IEnumerable<GeoPoint> points)
    {
        var total = 0d;
        var previous = start;
        foreach (var point in points)
        {
            if (previous is { } from)
            {
                total += GeoMath.DistanceKm(from, point);
            }

            previous = point;
        }

        return total;
    }

    private static double Leg(GeoPoint? from, GeoPoint? to) =>
        from is { } a && to is { } b ? GeoMath.DistanceKm(a, b) : 0;
}
