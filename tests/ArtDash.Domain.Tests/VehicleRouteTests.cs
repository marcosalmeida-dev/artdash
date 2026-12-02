using ArtDash.Domain.Deliveries;

namespace ArtDash.Domain.Tests;

/// <summary>A vehicle's coverage and service state, an order's vehicle, and a run changing vehicle or driver.</summary>
public sealed class VehicleRouteTests
{
    private static readonly DateTime Now = TestData.Now;

    private static readonly GeoPoint[] Square =
        [new(-23.555, -46.665), new(-23.555, -46.645), new(-23.575, -46.645), new(-23.575, -46.665)];

    // ------------------------------------------------------------ vehicle

    [Fact]
    public void Coverage_is_normalized_and_validated()
    {
        var vehicle = TestData.Vehicle();

        vehicle.SetCoverage(Square, ["Moema", " moema ", "São Paulo", ""], ["045", "04000-000 a 04999-999", "045"]);

        vehicle.CoverageArea.Count.ShouldBe(4);
        vehicle.CoverageDistricts.ShouldBe(["Moema", "São Paulo"]);
        vehicle.CoverageZipRanges.ShouldBe(["04500000-04599999", "04000000-04999999"]);
        vehicle.HasCoverage.ShouldBeTrue();
        vehicle.ParsedZipRanges().Select(r => r.ToDisplay()).ShouldBe(["04500-000 a 04599-999", "04000-000 a 04999-999"]);
    }

    [Fact]
    public void An_area_needs_three_valid_points_and_ranges_must_parse()
    {
        var vehicle = TestData.Vehicle();

        Should.Throw<DomainException>(() => vehicle.SetCoverage([Square[0], Square[1]], [], []));
        Should.Throw<DomainException>(() => vehicle.SetCoverage([Square[0], Square[1], new GeoPoint(0, 0)], [], []));
        Should.Throw<DomainException>(() => vehicle.SetCoverage([], [], ["abc"]));

        vehicle.SetCoverage([], [], []);
        vehicle.HasCoverage.ShouldBeFalse();
    }

    [Fact]
    public void A_vehicle_out_of_service_cannot_take_new_runs_until_it_returns()
    {
        var vehicle = TestData.Vehicle();
        vehicle.MarkOutOfService("Quebra do eixo", Now);

        vehicle.IsInService.ShouldBeFalse();
        vehicle.OutOfServiceSince.ShouldBe(Now);
        Should.Throw<DomainException>(() => Delivery.Plan("E1", TestData.Driver(), vehicle, Now, [Guid.NewGuid()], null));

        vehicle.ReturnToService();
        vehicle.IsInService.ShouldBeTrue();
        vehicle.OutOfServiceReason.ShouldBeNull();
    }

    [Fact]
    public void Going_out_of_service_needs_a_reason_and_keeps_the_first_date()
    {
        var vehicle = TestData.Vehicle();

        Should.Throw<DomainException>(() => vehicle.MarkOutOfService(" ", Now));

        vehicle.MarkOutOfService("Quebra", Now);
        vehicle.MarkOutOfService("Manutenção", Now.AddHours(2));
        vehicle.OutOfServiceSince.ShouldBe(Now);
        vehicle.OutOfServiceReason.ShouldBe("Manutenção");
    }

    [Fact]
    public void An_inactive_driver_cannot_take_a_vehicle()
    {
        var driver = TestData.Driver();
        driver.IsActive = false;

        Should.Throw<DomainException>(() => TestData.Vehicle().AssignDriver(driver));
    }

    // ------------------------------------------------------------ order

    [Fact]
    public void The_automatic_assignment_never_overrides_a_manual_choice()
    {
        var order = TestData.ConfirmedOrder();
        var chosen = Guid.NewGuid();

        order.TryAutoAssignVehicle(Guid.NewGuid()).ShouldBeTrue();
        order.AssignVehicle(chosen, manual: true);

        order.TryAutoAssignVehicle(Guid.NewGuid()).ShouldBeFalse();
        order.VehicleId.ShouldBe(chosen);
        order.VehicleAssignedManually.ShouldBeTrue();

        order.AssignVehicle(null, manual: false);
        order.VehicleAssignedManually.ShouldBeFalse();
    }

    [Fact]
    public void An_order_on_a_run_follows_the_run_vehicle()
    {
        var order = TestData.ConfirmedOrder();
        var deliveryId = Guid.NewGuid();
        var vehicleId = Guid.NewGuid();

        order.AssignToDelivery(deliveryId, vehicleId);

        order.VehicleId.ShouldBe(vehicleId);
        order.TryAutoAssignVehicle(Guid.NewGuid()).ShouldBeFalse();
        Should.Throw<DomainException>(() => order.AssignVehicle(Guid.NewGuid(), manual: true));

        var substitute = Guid.NewGuid();
        order.FollowRunVehicle(deliveryId, substitute);
        order.VehicleId.ShouldBe(substitute);
        Should.Throw<DomainException>(() => order.FollowRunVehicle(Guid.NewGuid(), substitute));
    }

    [Fact]
    public void A_closed_order_keeps_its_vehicle_and_address()
    {
        var order = TestData.ConfirmedOrder();
        order.Cancel("Cliente desistiu", Now, "teste");

        Should.Throw<DomainException>(() => order.AssignVehicle(Guid.NewGuid(), manual: true));
        Should.Throw<DomainException>(() => order.ChangeDeliveryAddress(TestData.Address()));
        order.LocateDeliveryAddress(new GeoPoint(-23.5, -46.6), LocationAccuracy.Exact).ShouldBeFalse();
    }

    [Fact]
    public void Locating_the_delivery_address_records_the_accuracy()
    {
        var order = TestData.ConfirmedOrder();

        order.LocateDeliveryAddress(new GeoPoint(-23.1234567, -46.7654321), LocationAccuracy.Street).ShouldBeTrue();

        order.DeliveryAddress.Latitude.ShouldBe(-23.123457);
        order.DeliveryAddress.Longitude.ShouldBe(-46.765432);
        order.DeliveryAddress.Accuracy.ShouldBe(LocationAccuracy.Street);
    }

    [Fact]
    public void The_same_place_ignores_complement_accents_and_case()
    {
        var saved = TestData.Address();
        var typed = TestData.Address();
        typed.Complement = "Apto 12";
        typed.Street = "AVENIDA  PAULISTA";
        typed.City = "Sao Paulo";
        typed.ZipCode = "01310-100";

        typed.IsSamePlaceAs(saved).ShouldBeTrue();

        typed.Number = "1001";
        typed.IsSamePlaceAs(saved).ShouldBeFalse();
    }

    // ------------------------------------------------------------ run

    private static Delivery Run() =>
        Delivery.Plan("E00001", TestData.Driver(), TestData.Vehicle(), Now, [Guid.NewGuid(), Guid.NewGuid()], null);

    [Fact]
    public void A_run_on_the_road_moves_to_another_vehicle_keeping_its_stops()
    {
        var run = Run();
        run.Start(Now);
        var first = run.VehicleId;
        var substitute = new Vehicle { Plate = "XYZ9K87", Type = VehicleType.Truck };

        run.ClearDomainEvents();
        run.ChangeVehicle(substitute, "Quebra", Now.AddHours(1));

        run.VehicleId.ShouldBe(substitute.Id);
        run.PreviousVehicleId.ShouldBe(first);
        run.VehicleChangedAt.ShouldBe(Now.AddHours(1));
        run.VehicleChangeReason.ShouldBe("Quebra");
        run.Stops.Count.ShouldBe(2);
        run.GetDomainEvents().OfType<DeliveryReassignedEvent>().ShouldHaveSingleItem();
    }

    [Fact]
    public void A_run_cannot_move_to_a_vehicle_out_of_service_nor_after_it_ended()
    {
        var run = Run();
        var broken = new Vehicle { Plate = "XYZ9K87" };
        broken.MarkOutOfService("Quebra", Now);

        Should.Throw<DomainException>(() => run.ChangeVehicle(broken, null, Now));

        run.Cancel("Sem carga", Now);
        Should.Throw<DomainException>(() => run.ChangeVehicle(new Vehicle { Plate = "QWE1R23" }, null, Now));
        Should.Throw<DomainException>(() => run.ChangeDriver(TestData.Driver()));
    }

    [Fact]
    public void Another_driver_can_take_an_open_run()
    {
        var run = Run();
        var driver = new Driver { UserId = Guid.NewGuid(), Name = "João" };

        run.ChangeDriver(driver);

        run.DriverId.ShouldBe(driver.Id);
    }
}
