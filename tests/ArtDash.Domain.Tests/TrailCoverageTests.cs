using ArtDash.Domain.Deliveries;

namespace ArtDash.Domain.Tests;

/// <summary>Learning a vehicle's route from its tracker history: stops, delivery stops and the outline around them.</summary>
public sealed class TrailCoverageTests
{
    private static readonly DateTime Morning = new(2026, 11, 24, 11, 0, 0, DateTimeKind.Utc);
    private static readonly GeoPoint Store = new(-27.6886, -48.7783);

    private static TrailSample Moving(double lat, double lng, int minute) => new(new GeoPoint(lat, lng), Morning.AddMinutes(minute), 40, true);

    private static TrailSample Still(double lat, double lng, int minute, bool? ignition = true) =>
        new(new GeoPoint(lat, lng), Morning.AddMinutes(minute), 0, ignition);

    [Fact]
    public void A_stop_lasts_from_the_first_still_reading_until_it_moves_again()
    {
        var stops = TrailCoverage.FindStops(
        [
            Moving(-27.60, -48.60, 0),
            Still(-27.61, -48.61, 5),
            Still(-27.6101, -48.6101, 8, ignition: false),
            Still(-27.6100, -48.6102, 12, ignition: false),
            Moving(-27.62, -48.62, 17),
            Still(-27.63, -48.63, 25)
        ]);

        stops.Count.ShouldBe(2);
        stops[0].ArrivedAt.ShouldBe(Morning.AddMinutes(5));
        stops[0].Duration.ShouldBe(TimeSpan.FromMinutes(12));
        stops[0].Point.Latitude.ShouldBe(-27.61, 0.001);
        stops[1].Duration.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public void Readings_far_apart_are_different_stops_even_when_still()
    {
        var stops = TrailCoverage.FindStops([Still(-27.61, -48.61, 0), Still(-27.62, -48.61, 10), Moving(-27.63, -48.61, 20)]);

        stops.Count.ShouldBe(2);
    }

    [Fact]
    public void The_store_the_vehicle_s_bases_and_short_or_long_stops_are_not_deliveries()
    {
        var garage = new GeoPoint(-27.669, -48.796);
        var customer = new GeoPoint(-27.59, -48.55);
        var stops = new List<TrailStop>
        {
            new(garage, Morning.AddHours(-12), TimeSpan.FromHours(11)),              // the night at the garage
            new(new GeoPoint(-27.6695, -48.7955), Morning, TimeSpan.FromMinutes(20)), // back at the garage for a while
            new(new GeoPoint(-27.6880, -48.7790), Morning, TimeSpan.FromMinutes(30)), // loading at the store
            new(customer, Morning, TimeSpan.FromMinutes(15)),                          // a delivery
            new(new GeoPoint(-27.58, -48.54), Morning, TimeSpan.FromMinutes(1)),       // a traffic light
        };

        var deliveries = TrailCoverage.DeliveryStops(stops, Store);

        deliveries.Select(s => s.Point).ShouldBe([customer]);
    }

    [Fact]
    public void The_area_bends_around_the_stops_and_keeps_every_one_inside()
    {
        // An L of stops: two arms of about 9 km. A convex hull would also take the empty corner.
        var stops = new List<GeoPoint>();
        for (var i = 0; i <= 8; i++)
        {
            stops.Add(new GeoPoint(-27.50 - i * 0.01, -48.60));
            stops.Add(new GeoPoint(-27.50 - i * 0.01, -48.59));
            stops.Add(new GeoPoint(-27.58, -48.58 + i * 0.01));
            stops.Add(new GeoPoint(-27.59, -48.58 + i * 0.01));
        }

        var area = TrailCoverage.Area(stops);

        area.Count.ShouldBeGreaterThanOrEqualTo(3);
        area.Count.ShouldBeLessThanOrEqualTo(Vehicle.MaxAreaPoints);
        GeoMath.IsInside(new GeoPoint(-27.52, -48.53), area).ShouldBeFalse(); // the empty corner
        foreach (var stop in stops)
        {
            (GeoMath.DistanceToPolygonKm(stop, area) ?? 0).ShouldBeLessThan(0.25);
        }
    }

    [Fact]
    public void An_isolated_trip_does_not_stretch_the_area()
    {
        var stops = new List<GeoPoint>();
        for (var i = 0; i < 5; i++)
        {
            for (var j = 0; j < 5; j++)
            {
                stops.Add(new GeoPoint(-27.60 + i * 0.005, -48.60 + j * 0.005));
            }
        }

        var faraway = new GeoPoint(-27.20, -48.60);
        stops.Add(faraway);

        var area = TrailCoverage.Area(stops);

        GeoMath.DistanceToPolygonKm(faraway, area)!.Value.ShouldBeGreaterThan(30);
    }

    [Fact]
    public void Fewer_than_three_places_give_no_area()
    {
        TrailCoverage.Area([new GeoPoint(-27.6, -48.6), new GeoPoint(-27.6, -48.6), new GeoPoint(-27.61, -48.6)]).ShouldBeEmpty();
    }
}
