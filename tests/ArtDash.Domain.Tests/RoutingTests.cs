using ArtDash.Domain.Deliveries;

namespace ArtDash.Domain.Tests;

/// <summary>Coverage areas, the nearest-route rule with its tie-breaker, and the stop sequence.</summary>
public sealed class RoutingTests
{
    // A square of about 2.2 km around Avenida Paulista and another one 5.5 km south of it (Moema).
    private static readonly GeoPoint[] Paulista =
        [new(-23.555, -46.665), new(-23.555, -46.645), new(-23.575, -46.645), new(-23.575, -46.665)];

    private static readonly GeoPoint[] Moema =
        [new(-23.595, -46.675), new(-23.595, -46.655), new(-23.615, -46.655), new(-23.615, -46.675)];

    private static readonly GeoPoint InPaulista = new(-23.5653, -46.6519);
    private static readonly GeoPoint InMoema = new(-23.6009, -46.6627);

    private static RouteCandidate Candidate(
        IReadOnlyList<GeoPoint>? area = null,
        int orders = 0,
        string[]? districts = null,
        string[]? zipRanges = null,
        IReadOnlyList<GeoPoint>? stops = null) =>
        new(Guid.NewGuid(), area ?? [], districts ?? [],
            (zipRanges ?? []).Select(r => ZipRange.TryParse(r, out var range) ? range : throw new ArgumentException(r)).ToList(),
            stops ?? [], orders);

    private static RouteTarget At(GeoPoint point, string? district = null, string? zip = null) =>
        new(point, district, "São Paulo", zip);

    [Fact]
    public void Only_routes_in_the_tie_group_are_the_rule_s_own_choice()
    {
        var paulista = Candidate(Paulista, orders: 5);
        var alsoPaulista = Candidate(Paulista, orders: 0);
        var moema = Candidate(Moema);
        RouteCandidate[] candidates = [paulista, alsoPaulista, moema];

        // Both Paulista routes are at 0 km: either could be picked, whatever their order count.
        RouteAllocator.IsAmongNearest(At(InPaulista), candidates, paulista.VehicleId).ShouldBeTrue();
        RouteAllocator.IsAmongNearest(At(InPaulista), candidates, alsoPaulista.VehicleId).ShouldBeTrue();
        RouteAllocator.IsAmongNearest(At(InPaulista), candidates, moema.VehicleId).ShouldBeFalse();
        RouteAllocator.IsAmongNearest(At(InPaulista), candidates, Guid.NewGuid()).ShouldBeFalse();
    }

    // ------------------------------------------------------------ geometry

    [Fact]
    public void Distances_are_great_circle_kilometres()
    {
        // Avenida Paulista, 1000 to Avenida Brigadeiro Faria Lima, 3477: about 3.8 km in a straight line.
        GeoMath.DistanceKm(new GeoPoint(-23.5653, -46.6519), new GeoPoint(-23.5868, -46.6812)).ShouldBe(3.8, 0.2);
        GeoMath.DistanceKm(InPaulista, InPaulista).ShouldBe(0);
    }

    [Fact]
    public void A_point_is_inside_or_at_a_distance_from_a_polygon()
    {
        GeoMath.IsInside(InPaulista, Paulista).ShouldBeTrue();
        GeoMath.IsInside(InMoema, Paulista).ShouldBeFalse();

        GeoMath.DistanceToPolygonKm(InPaulista, Paulista).ShouldBe(0);

        // Moema's point is ~2.9 km south of the Paulista square's southern edge (-23.575).
        GeoMath.DistanceToPolygonKm(InMoema, Paulista)!.Value.ShouldBe(2.9, 0.2);
        GeoMath.DistanceToPolygonKm(InMoema, []).ShouldBeNull();
    }

    [Fact]
    public void Zero_coordinates_are_not_a_position()
    {
        new GeoPoint(0, 0).IsValid.ShouldBeFalse();
        new GeoPoint(-91, 0).IsValid.ShouldBeFalse();
        GeoPoint.From(null, -46.6).ShouldBeNull();
        GeoPoint.From(-23.5, -46.6).ShouldNotBeNull();
    }

    [Theory]
    [InlineData("045", "04538133", true)]
    [InlineData("045", "04638133", false)]
    [InlineData("04000-000 a 04999-999", "04538-133", true)]
    [InlineData("04000000-04999999", "05402000", false)]
    [InlineData("01310-100", "01310100", true)]
    public void Cep_ranges_accept_prefixes_and_intervals(string text, string zip, bool contains)
    {
        ZipRange.TryParse(text, out var range).ShouldBeTrue();
        range.Contains(zip).ShouldBe(contains);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("123456789")]
    public void Invalid_cep_ranges_are_rejected(string text) => ZipRange.TryParse(text, out _).ShouldBeFalse();

    [Fact]
    public void Names_match_without_accents_case_or_extra_spaces()
    {
        TextMatch.SameName("São Paulo", "sao  PAULO ").ShouldBeTrue();
        TextMatch.SameName("Moema", "Moema Pássaros").ShouldBeFalse();
        TextMatch.SameName("", "").ShouldBeFalse();
    }

    // ------------------------------------------------------------ nearest route

    [Fact]
    public void An_order_goes_to_the_vehicle_whose_area_contains_it()
    {
        var paulista = Candidate(Paulista, orders: 9);
        var moema = Candidate(Moema, orders: 0);

        var best = RouteAllocator.Best(At(InMoema), [paulista, moema]);

        best!.VehicleId.ShouldBe(moema.VehicleId);
        best.Match.ShouldBe(RouteMatch.InsideArea);
        best.DistanceKm.ShouldBe(0);
    }

    [Fact]
    public void Equally_near_routes_go_to_the_vehicle_with_fewer_orders()
    {
        var busy = Candidate(Paulista, orders: 7);
        var quiet = Candidate(Paulista, orders: 2);

        RouteAllocator.Best(At(InPaulista), [busy, quiet])!.VehicleId.ShouldBe(quiet.VehicleId);
    }

    [Fact]
    public void Routes_within_the_tolerance_count_as_a_tie()
    {
        // The point is inside the first area and ~0.6 km outside the second one.
        var point = new GeoPoint(-23.5600, -46.6550);
        var inside = Candidate(Paulista, orders: 5);
        var close = Candidate([new(-23.545, -46.649), new(-23.545, -46.630), new(-23.565, -46.630), new(-23.565, -46.649)], orders: 1);

        RouteAllocator.Fit(At(point), close).DistanceKm!.Value.ShouldBe(0.6, 0.1);

        RouteAllocator.Best(At(point), [inside, close], tieToleranceKm: 1)!.VehicleId.ShouldBe(close.VehicleId);
        RouteAllocator.Best(At(point), [inside, close], tieToleranceKm: 0)!.VehicleId.ShouldBe(inside.VehicleId);
    }

    [Fact]
    public void Beyond_the_tolerance_the_nearest_route_wins_however_busy()
    {
        var busyNear = Candidate(Paulista, orders: 30);
        var idleFar = Candidate(Moema, orders: 0);

        RouteAllocator.Best(At(InPaulista), [busyNear, idleFar], tieToleranceKm: 1)!.VehicleId.ShouldBe(busyNear.VehicleId);
    }

    [Fact]
    public void Districts_cities_and_cep_ranges_place_orders_without_a_position()
    {
        var byDistrict = Candidate(districts: ["Moema", "Vila Olímpia"], orders: 3);
        var byZip = Candidate(zipRanges: ["045"], orders: 1);
        var other = Candidate(Paulista);

        var target = new RouteTarget(null, "MOEMA", "São Paulo", "04077000");
        RouteAllocator.Best(target, [byDistrict, other])!.Match.ShouldBe(RouteMatch.District);

        var zipTarget = new RouteTarget(null, "Itaim Bibi", "São Paulo", "04538-133");
        var best = RouteAllocator.Best(zipTarget, [byDistrict, byZip, other]);
        best!.VehicleId.ShouldBe(byZip.VehicleId);
        best.Match.ShouldBe(RouteMatch.ZipRange);
    }

    [Fact]
    public void A_vehicle_without_an_area_competes_by_the_stops_it_already_has()
    {
        var withStops = Candidate(stops: [new GeoPoint(-23.6010, -46.6630)], orders: 1);
        var farArea = Candidate(Paulista);

        var best = RouteAllocator.Best(At(InMoema), [withStops, farArea]);

        best!.VehicleId.ShouldBe(withStops.VehicleId);
        best.Match.ShouldBe(RouteMatch.NearRoute);
    }

    [Fact]
    public void Without_anything_to_compare_there_is_no_choice()
    {
        var target = new RouteTarget(null, "Centro", "Campinas", null);

        RouteAllocator.Best(target, [Candidate(Paulista), Candidate(districts: ["Moema"])]).ShouldBeNull();
        RouteAllocator.Rank(target, [Candidate(Paulista)]).Single().IsKnown.ShouldBeFalse();
    }

    [Fact]
    public void A_batch_spreads_over_tied_vehicles()
    {
        var first = Candidate(Paulista);
        var second = Candidate(Paulista);
        var candidates = new List<RouteCandidate> { first, second };
        var counts = new Dictionary<Guid, int> { [first.VehicleId] = 0, [second.VehicleId] = 0 };

        for (var i = 0; i < 6; i++)
        {
            var best = RouteAllocator.Best(At(InPaulista), candidates)!;
            counts[best.VehicleId]++;
            var index = candidates.FindIndex(c => c.VehicleId == best.VehicleId);
            candidates[index] = candidates[index].WithOrder(InPaulista);
        }

        counts.Values.ShouldAllBe(c => c == 3);
    }

    [Fact]
    public void Substitutes_are_compared_by_the_average_distance_to_the_stops()
    {
        RouteTarget[] stops = [At(InMoema), At(new GeoPoint(-23.6050, -46.6650))];

        RouteAllocator.AverageDistanceKm(stops, Candidate(Moema)).ShouldBe(0);
        RouteAllocator.AverageDistanceKm(stops, Candidate(Paulista))!.Value.ShouldBeGreaterThan(2);
        RouteAllocator.AverageDistanceKm(stops, Candidate()).ShouldBeNull();
    }

    // ------------------------------------------------------------ stop sequence

    [Fact]
    public void Stops_are_sequenced_from_the_store_by_proximity()
    {
        var store = new GeoPoint(-23.5653, -46.6519);
        (string Name, GeoPoint? Point)[] stops =
        [
            ("far", new GeoPoint(-23.6200, -46.6519)),
            ("nowhere", null),
            ("near", new GeoPoint(-23.5750, -46.6519)),
            ("middle", new GeoPoint(-23.5950, -46.6519))
        ];

        var sequence = RouteOptimizer.Sequence(store, stops, s => s.Point);

        sequence.Select(s => s.Name).ShouldBe(["near", "middle", "far", "nowhere"]);
        RouteOptimizer.PathKm(store, sequence.Where(s => s.Point is not null).Select(s => s.Point!.Value)).ShouldBe(6.1, 0.2);
    }

    [Fact]
    public void Two_opt_untangles_a_crossing_path()
    {
        var store = new GeoPoint(0.001, 0.001);
        GeoPoint[] square = [new(0.01, 0.01), new(0.01, 0.03), new(0.03, 0.01), new(0.03, 0.03)];

        var sequence = RouteOptimizer.Sequence(store, square, p => p);
        var length = RouteOptimizer.PathKm(store, sequence);

        // Going around the square is shorter than any path that crosses it.
        length.ShouldBeLessThan(RouteOptimizer.PathKm(store, [square[0], square[3], square[1], square[2]]));
    }
}
