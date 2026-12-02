namespace ArtDash.Domain.Deliveries;

/// <summary>One tracker reading of a vehicle's past path.</summary>
public readonly record struct TrailSample(GeoPoint Point, DateTime RecordedAt, double? SpeedKmh, bool? Ignition)
{
    /// <summary>Engine off or (almost) not moving.</summary>
    public bool IsStill => Ignition == false || SpeedKmh is <= TrailCoverage.StillSpeedKmh;
}

/// <summary>A place where the vehicle stood still, from its arrival until it moved again.</summary>
public sealed record TrailStop(GeoPoint Point, DateTime ArrivedAt, TimeSpan Duration);

/// <summary>
/// Learns a vehicle's route from its tracker history: the places where it stopped to deliver (not the roads it
/// drove on, which would also cover every town on the way) and the outline around them, to be used as its
/// coverage area. Stops at the store, at the places where the vehicle spends the night (garage, the driver's
/// home) and the isolated ones are left out.
/// </summary>
public static class TrailCoverage
{
    public const double StillSpeedKmh = 5;

    /// <summary>Readings within this distance of the first one of a stop belong to the same stop (GPS drift).</summary>
    public const double StopRadiusKm = 0.15;

    public static readonly TimeSpan MinDeliveryStop = TimeSpan.FromMinutes(3);

    /// <summary>Longer than this it is a base (garage, the driver's home, a night), not a delivery.</summary>
    public static readonly TimeSpan MaxDeliveryStop = TimeSpan.FromHours(3);

    /// <summary>Stops this close to the store or to a base are not deliveries.</summary>
    public const double BaseRadiusKm = 1.5;

    /// <summary>A stop needs this many other stops within <see cref="NeighbourhoodKm"/> to count (one-off trips are left out).</summary>
    public const int MinNeighbours = 2;

    public const double NeighbourhoodKm = 3;

    /// <summary>The outline follows the stops: no edge longer than this while a stop lets it bend inwards.</summary>
    public const double MaxEdgeKm = 2.5;

    /// <summary>Stops closer than this are one point of the outline.</summary>
    private const double MergeKm = 0.2;

    private const double KmPerDegreeLatitude = 110.574;
    private const double KmPerDegreeLongitudeAtEquator = 111.320;

    /// <summary>Every stop in the path, oldest first. Samples may come in any order.</summary>
    public static IReadOnlyList<TrailStop> FindStops(IEnumerable<TrailSample> samples)
    {
        var path = samples.Where(s => s.Point.IsValid).OrderBy(s => s.RecordedAt).ToList();
        var stops = new List<TrailStop>();

        var i = 0;
        while (i < path.Count)
        {
            if (!path[i].IsStill)
            {
                i++;
                continue;
            }

            var anchor = path[i].Point;
            var points = new List<GeoPoint> { anchor };
            var last = i;
            while (last + 1 < path.Count && path[last + 1].IsStill && GeoMath.DistanceKm(anchor, path[last + 1].Point) <= StopRadiusKm)
            {
                last++;
                points.Add(path[last].Point);
            }

            // It stood there until the next reading, the one where it is moving (or somewhere else).
            var until = last + 1 < path.Count ? path[last + 1].RecordedAt : path[last].RecordedAt;
            stops.Add(new TrailStop(GeoMath.Centroid(points) ?? anchor, path[i].RecordedAt, until - path[i].RecordedAt));
            i = last + 1;
        }

        return stops;
    }

    /// <summary>The stops that look like deliveries: a few minutes long, away from the store and from the vehicle's bases.</summary>
    public static IReadOnlyList<TrailStop> DeliveryStops(IReadOnlyList<TrailStop> stops, GeoPoint? store)
    {
        var bases = stops.Where(s => s.Duration > MaxDeliveryStop).Select(s => s.Point).ToList();
        if (store is { IsValid: true } depot)
        {
            bases.Add(depot);
        }

        return stops
            .Where(s => s.Duration >= MinDeliveryStop && s.Duration <= MaxDeliveryStop)
            .Where(s => !bases.Any(b => GeoMath.DistanceKm(b, s.Point) <= BaseRadiusKm))
            .ToList();
    }

    /// <summary>
    /// The outline around the stops (a concave hull: the convex hull bent inwards wherever a long edge passes a
    /// stop), with at most <paramref name="maxPoints"/> vertices. Empty when fewer than 3 distinct places remain.
    /// </summary>
    public static IReadOnlyList<GeoPoint> Area(IReadOnlyCollection<GeoPoint> stops, int maxPoints = Vehicle.MaxAreaPoints)
    {
        var valid = stops.Where(p => p.IsValid).ToList();
        var kept = valid
            .Where((p, i) => valid.Where((o, j) => j != i && GeoMath.DistanceKm(o, p) <= NeighbourhoodKm).Take(MinNeighbours).Count() == MinNeighbours)
            .ToList();

        if (kept.Count < 3)
        {
            kept = valid;
        }

        if (kept.Count < 3)
        {
            return [];
        }

        var origin = GeoMath.Centroid(kept)!.Value;
        var kmPerDegreeLongitude = KmPerDegreeLongitudeAtEquator * Math.Cos(origin.Latitude * Math.PI / 180);
        Plane ToPlane(GeoPoint p) => new((p.Longitude - origin.Longitude) * kmPerDegreeLongitude, (p.Latitude - origin.Latitude) * KmPerDegreeLatitude);
        GeoPoint ToEarth(Plane p) => new(
            Math.Round(origin.Latitude + p.Y / KmPerDegreeLatitude, 6),
            Math.Round(origin.Longitude + p.X / kmPerDegreeLongitude, 6));

        var points = Merge(kept.Select(ToPlane), MergeKm);
        if (points.Count < 3)
        {
            return [];
        }

        var hull = ConvexHull(points);
        if (hull.Count < 3)
        {
            return [];
        }

        Dig(hull, points, MaxEdgeKm);

        var outline = Simplify(hull, maxPoints);
        return outline.Select(ToEarth).ToList();
    }

    // ------------------------------------------------------------ geometry on a local plane (km)

    private readonly record struct Plane(double X, double Y);

    private static List<Plane> Merge(IEnumerable<Plane> points, double radius)
    {
        var merged = new List<Plane>();
        foreach (var point in points)
        {
            if (!merged.Any(m => Distance(m, point) <= radius))
            {
                merged.Add(point);
            }
        }

        return merged;
    }

    /// <summary>Andrew's monotone chain, counter-clockwise, without collinear points.</summary>
    private static List<Plane> ConvexHull(List<Plane> points)
    {
        var sorted = points.OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
        var hull = new List<Plane>();

        for (var pass = 0; pass < 2; pass++)
        {
            var start = hull.Count;
            foreach (var point in sorted)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], point) <= 0)
                {
                    hull.RemoveAt(hull.Count - 1);
                }

                hull.Add(point);
            }

            hull.RemoveAt(hull.Count - 1);
            sorted.Reverse();
        }

        return hull;
    }

    /// <summary>
    /// Bends long edges inwards: for an edge longer than <paramref name="maxEdge"/>, the inner point nearest to it
    /// becomes a vertex when both new edges are shorter, the outline stays simple and no point is left outside.
    /// </summary>
    private static void Dig(List<Plane> hull, List<Plane> points, double maxEdge)
    {
        var onHull = new HashSet<Plane>(hull);
        var changed = true;
        while (changed)
        {
            changed = false;
            for (var e = 0; e < hull.Count; e++)
            {
                var a = hull[e];
                var b = hull[(e + 1) % hull.Count];
                var length = Distance(a, b);
                if (length <= maxEdge)
                {
                    continue;
                }

                Plane? best = null;
                var bestDistance = double.MaxValue;
                foreach (var p in points)
                {
                    if (onHull.Contains(p))
                    {
                        continue;
                    }

                    var distance = DistanceToSegment(p, a, b);
                    if (distance >= bestDistance || Math.Max(Distance(a, p), Distance(p, b)) >= length || !ProjectsInside(p, a, b))
                    {
                        continue;
                    }

                    if (!KeepsSimple(hull, e, p) || points.Any(o => o != p && !onHull.Contains(o) && InTriangle(o, a, p, b)))
                    {
                        continue;
                    }

                    best = p;
                    bestDistance = distance;
                }

                if (best is { } vertex)
                {
                    hull.Insert(e + 1, vertex);
                    onHull.Add(vertex);
                    changed = true;
                    e--;
                }
            }
        }
    }

    /// <summary>The two new edges a-p and p-b cross no other edge of the outline.</summary>
    private static bool KeepsSimple(List<Plane> hull, int edge, Plane p)
    {
        var a = hull[edge];
        var b = hull[(edge + 1) % hull.Count];
        for (var i = 0; i < hull.Count; i++)
        {
            if (i == edge)
            {
                continue;
            }

            var c = hull[i];
            var d = hull[(i + 1) % hull.Count];
            if ((c != a && d != a && SegmentsCross(a, p, c, d)) || (c != b && d != b && SegmentsCross(p, b, c, d)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Douglas–Peucker on the closed outline with a growing tolerance until it fits <paramref name="maxPoints"/>.</summary>
    private static List<Plane> Simplify(List<Plane> outline, int maxPoints)
    {
        if (outline.Count <= maxPoints)
        {
            return outline;
        }

        for (var tolerance = 0.05; ; tolerance *= 1.5)
        {
            var closed = outline.Append(outline[0]).ToList();
            var kept = new bool[closed.Count];
            kept[0] = kept[^1] = true;
            Mark(closed, 0, closed.Count - 1, tolerance, kept);
            var result = closed.Where((_, i) => kept[i]).SkipLast(1).ToList();
            if (result.Count <= maxPoints && result.Count >= 3)
            {
                return result;
            }
        }

        static void Mark(List<Plane> points, int first, int last, double tolerance, bool[] kept)
        {
            var farthest = -1;
            var farthestDistance = tolerance;
            for (var i = first + 1; i < last; i++)
            {
                var distance = DistanceToSegment(points[i], points[first], points[last]);
                if (distance > farthestDistance)
                {
                    farthest = i;
                    farthestDistance = distance;
                }
            }

            if (farthest < 0)
            {
                return;
            }

            kept[farthest] = true;
            Mark(points, first, farthest, tolerance, kept);
            Mark(points, farthest, last, tolerance, kept);
        }
    }

    private static double Distance(Plane a, Plane b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static double Cross(Plane o, Plane a, Plane b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    private static bool ProjectsInside(Plane p, Plane a, Plane b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / (dx * dx + dy * dy);
        return t is > 0 and < 1;
    }

    private static double DistanceToSegment(Plane p, Plane a, Plane b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lengthSquared, 0, 1);
        return Distance(p, new Plane(a.X + t * dx, a.Y + t * dy));
    }

    private static bool SegmentsCross(Plane a, Plane b, Plane c, Plane d)
    {
        var d1 = Cross(c, d, a);
        var d2 = Cross(c, d, b);
        var d3 = Cross(a, b, c);
        var d4 = Cross(a, b, d);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    /// <summary>Strictly inside or on the edges of the triangle a-p-b.</summary>
    private static bool InTriangle(Plane o, Plane a, Plane p, Plane b)
    {
        var c1 = Cross(a, p, o);
        var c2 = Cross(p, b, o);
        var c3 = Cross(b, a, o);
        var hasNegative = c1 < 0 || c2 < 0 || c3 < 0;
        var hasPositive = c1 > 0 || c2 > 0 || c3 > 0;
        return !(hasNegative && hasPositive);
    }
}
