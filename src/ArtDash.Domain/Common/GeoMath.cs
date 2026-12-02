namespace ArtDash.Domain.Common;

/// <summary>A point on the map (WGS 84 degrees).</summary>
public readonly record struct GeoPoint(double Latitude, double Longitude)
{
    /// <summary>Real coordinates: within range and not the 0,0 that devices and geocoders report when they have none.</summary>
    public bool IsValid =>
        double.IsFinite(Latitude) && double.IsFinite(Longitude) &&
        Latitude is >= -90 and <= 90 &&
        Longitude is >= -180 and <= 180 &&
        !(Math.Abs(Latitude) < 0.0001 && Math.Abs(Longitude) < 0.0001);

    public static GeoPoint? From(double? latitude, double? longitude) =>
        latitude is { } lat && longitude is { } lng && new GeoPoint(lat, lng) is { IsValid: true } point ? point : null;

    public static GeoPoint? From(Address? address) => address is null ? null : From(address.Latitude, address.Longitude);
}

/// <summary>
/// Distances on the earth's surface, good enough for routing inside a city or a state: haversine between
/// points, and a local flat projection for the distance from a point to a segment or a polygon.
/// </summary>
public static class GeoMath
{
    private const double EarthRadiusKm = 6371.0088;

    public static double DistanceKm(GeoPoint a, GeoPoint b)
    {
        var dLat = ToRadians(b.Latitude - a.Latitude);
        var dLng = ToRadians(b.Longitude - a.Longitude);
        var h = Math.Pow(Math.Sin(dLat / 2), 2) +
                Math.Cos(ToRadians(a.Latitude)) * Math.Cos(ToRadians(b.Latitude)) * Math.Pow(Math.Sin(dLng / 2), 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1, Math.Sqrt(h)));
    }

    /// <summary>Ray casting. A polygon with fewer than 3 vertices contains nothing.</summary>
    public static bool IsInside(GeoPoint point, IReadOnlyList<GeoPoint> polygon)
    {
        if (polygon.Count < 3)
        {
            return false;
        }

        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            var crosses = (a.Latitude > point.Latitude) != (b.Latitude > point.Latitude) &&
                          point.Longitude < (b.Longitude - a.Longitude) * (point.Latitude - a.Latitude) / (b.Latitude - a.Latitude) + a.Longitude;
            if (crosses)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>Zero inside the polygon, otherwise the distance to its nearest edge. Null for an empty polygon.</summary>
    public static double? DistanceToPolygonKm(GeoPoint point, IReadOnlyList<GeoPoint> polygon)
    {
        switch (polygon.Count)
        {
            case 0:
                return null;
            case 1:
                return DistanceKm(point, polygon[0]);
        }

        if (IsInside(point, polygon))
        {
            return 0;
        }

        var best = double.MaxValue;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            best = Math.Min(best, DistanceToSegmentKm(point, polygon[j], polygon[i]));
        }

        return best;
    }

    /// <summary>Distance from a point to the segment a–b (equirectangular projection around the point).</summary>
    public static double DistanceToSegmentKm(GeoPoint point, GeoPoint a, GeoPoint b)
    {
        var kmPerDegLat = Math.PI * EarthRadiusKm / 180;
        var kmPerDegLng = kmPerDegLat * Math.Cos(ToRadians(point.Latitude));

        var ax = (a.Longitude - point.Longitude) * kmPerDegLng;
        var ay = (a.Latitude - point.Latitude) * kmPerDegLat;
        var bx = (b.Longitude - point.Longitude) * kmPerDegLng;
        var by = (b.Latitude - point.Latitude) * kmPerDegLat;

        var dx = bx - ax;
        var dy = by - ay;
        var lengthSquared = dx * dx + dy * dy;
        var t = lengthSquared == 0 ? 0 : Math.Clamp(-(ax * dx + ay * dy) / lengthSquared, 0, 1);

        var x = ax + t * dx;
        var y = ay + t * dy;
        return Math.Sqrt(x * x + y * y);
    }

    /// <summary>The nearest of <paramref name="points"/>, or null when there are none.</summary>
    public static double? DistanceToNearestKm(GeoPoint point, IEnumerable<GeoPoint> points)
    {
        double? best = null;
        foreach (var other in points)
        {
            var distance = DistanceKm(point, other);
            if (best is null || distance < best)
            {
                best = distance;
            }
        }

        return best;
    }

    /// <summary>Average of the vertices: a label position and a reference point for a small area.</summary>
    public static GeoPoint? Centroid(IReadOnlyCollection<GeoPoint> points) =>
        points.Count == 0
            ? null
            : new GeoPoint(points.Average(p => p.Latitude), points.Average(p => p.Longitude));

    private static double ToRadians(double degrees) => degrees * Math.PI / 180;
}
