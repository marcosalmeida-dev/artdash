using ArtDash.Application.Common.Extensions;
using ArtDash.Application.Features.Deliveries;
using ArtDash.Application.Features.Routing;
using ArtDash.Domain.Common;
using ArtDash.Domain.Customers;
using ArtDash.Domain.Deliveries;
using ArtDash.Domain.Orders;
using ArtDash.Shared.Contracts.Deliveries;

namespace ArtDash.Application.Tests;

/// <summary>Vehicle route validation and the batch distribution of orders.</summary>
public sealed class RoutingApplicationTests
{
    private static readonly GeoPoint[] Square =
        [new(-23.555, -46.665), new(-23.555, -46.645), new(-23.575, -46.645), new(-23.575, -46.665)];

    private static SaveVehicleRequest Vehicle() => new()
    {
        Plate = "ABC1D23",
        Type = VehicleType.Truck,
        Color = "#2F6FED",
        CoverageArea = Square.Select(p => new GeoPointDto(p.Latitude, p.Longitude)).ToList(),
        CoverageDistricts = ["Moema"],
        CoverageZipRanges = ["045", "04000-000 a 04999-999"]
    };

    [Fact]
    public void A_vehicle_with_a_complete_route_is_valid()
    {
        var result = new SaveVehicleRequestValidator().Validate(Vehicle());

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Errors.Select(e => e.ErrorMessage)));
    }

    [Fact]
    public void An_open_area_a_bad_colour_and_a_bad_cep_range_are_rejected()
    {
        var request = Vehicle();
        request.CoverageArea = request.CoverageArea.Take(2).ToList();
        request.Color = "azul";
        request.CoverageZipRanges = ["04ABC"];

        var result = new SaveVehicleRequestValidator().Validate(request);

        result.Errors.Select(e => e.PropertyName).ShouldBe(
            ["CoverageArea", "Color", "CoverageZipRanges[0]"], ignoreOrder: true);
    }

    [Fact]
    public void A_breakdown_needs_a_reason()
    {
        var result = new ReplaceVehicleCommandValidator().Validate(new ReplaceVehicleCommand(Guid.NewGuid(), new ReplaceVehicleRequest()));

        result.IsValid.ShouldBeFalse();
    }

    [Fact]
    public void Broken_coordinates_from_a_form_are_dropped()
    {
        var dto = new AddressDto { Street = "Rua A", Number = "1", City = "São Paulo", State = "sp", Latitude = 0, Longitude = 0, Accuracy = LocationAccuracy.Exact };

        var address = dto.ToDomain();

        address.HasCoordinates.ShouldBeFalse();
        address.Accuracy.ShouldBeNull();
        address.State.ShouldBe("SP");
    }

    [Fact]
    public void A_batch_of_orders_is_spread_over_equally_near_vehicles_and_skips_spares()
    {
        var first = RouteVehicle("AAA1A11");
        var second = RouteVehicle("BBB2B22");
        var spare = RouteVehicle("CCC3C33", reserve: true);
        var broken = RouteVehicle("DDD4D44");
        broken.MarkOutOfService("Quebra", DateTime.UtcNow);

        List<VehicleRoute> routes = [Route(first, orders: 1), Route(second), Route(spare), Route(broken)];
        var orders = Enumerable.Range(0, 5).Select(_ => OrderAt(-23.5653, -46.6519)).ToList();

        var (changed, withoutRoute) = RouteAssignment.AutoAssign(orders, routes, tieToleranceKm: 1);

        changed.ShouldBe(5);
        withoutRoute.ShouldBe(0);
        orders.Count(o => o.VehicleId == first.Id).ShouldBe(2);
        orders.Count(o => o.VehicleId == second.Id).ShouldBe(3);
        orders.ShouldAllBe(o => o.VehicleId != spare.Id && o.VehicleId != broken.Id);
        orders.ShouldAllBe(o => !o.VehicleAssignedManually);
    }

    [Fact]
    public void Orders_no_route_covers_stay_without_a_vehicle()
    {
        List<VehicleRoute> routes = [Route(RouteVehicle("AAA1A11"))];
        var faraway = OrderAt(-22.9068, -43.1729, city: "Rio de Janeiro");
        faraway.DeliveryAddress.ClearLocation();

        var (changed, withoutRoute) = RouteAssignment.AutoAssign([faraway], routes, tieToleranceKm: 1);

        changed.ShouldBe(0);
        withoutRoute.ShouldBe(1);
        faraway.VehicleId.ShouldBeNull();
    }

    private static Vehicle RouteVehicle(string plate, bool reserve = false)
    {
        var vehicle = new Vehicle { Plate = plate, Type = VehicleType.Truck, IsReserve = reserve };
        vehicle.SetCoverage(Square, [], []);
        return vehicle;
    }

    private static VehicleRoute Route(Vehicle vehicle, int orders = 0) =>
        new(vehicle, RouteCandidate.From(vehicle, [], orders));

    private static Order OrderAt(double latitude, double longitude, string city = "São Paulo")
    {
        var address = new Address { ZipCode = "01310100", Street = "Avenida Paulista", Number = "1000", District = "Bela Vista", City = city, State = "SP" };
        address.SetLocation(new GeoPoint(latitude, longitude), LocationAccuracy.Exact);
        var order = Order.Create("000001", TrackingCodeGenerator.New(), new Customer { Name = "Cliente" }, OrderChannel.Backoffice,
            PaymentTiming.OnDelivery, PaymentMethod.Cash, address, null, DateTime.UtcNow, "teste");
        order.AddItem(Guid.NewGuid(), "Produto", null, UnitOfMeasure.Unit, 10m, 1);
        return order;
    }
}
