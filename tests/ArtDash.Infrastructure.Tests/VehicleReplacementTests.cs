using ArtDash.Application.Common.Exceptions;
using ArtDash.Application.Common.Interfaces;
using ArtDash.Application.Features.Deliveries;
using ArtDash.Application.Features.Routing;
using ArtDash.Domain.Common;
using ArtDash.Domain.Customers;
using ArtDash.Domain.Deliveries;
using ArtDash.Domain.Orders;
using ArtDash.Infrastructure.MultiTenancy;
using ArtDash.Infrastructure.Persistence;
using ArtDash.Infrastructure.Persistence.Interceptors;
using ArtDash.Shared.Contracts.Deliveries;
using ArtDash.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace ArtDash.Infrastructure.Tests;

/// <summary>
/// The breakdown flow and the driver moves, end to end through the handlers and EF Core (in memory): what ends
/// up on which vehicle and with which driver.
/// </summary>
public sealed class VehicleReplacementTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 14, 0, 0, DateTimeKind.Utc);

    private static readonly GeoPoint[] West =
        [new(-23.535, -46.700), new(-23.545, -46.672), new(-23.572, -46.668), new(-23.578, -46.690), new(-23.566, -46.718), new(-23.545, -46.718)];

    private static readonly GeoPoint[] South =
        [new(-23.578, -46.692), new(-23.580, -46.660), new(-23.598, -46.648), new(-23.618, -46.652), new(-23.620, -46.680), new(-23.600, -46.698)];

    private readonly CurrentTenant _tenant = new();
    private readonly DbContextOptions<ApplicationDbContext> _options;

    public VehicleReplacementTests()
    {
        _tenant.Set(Guid.NewGuid(), "test");
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(new TestUser(), _tenant, TimeProvider.System))
            .Options;
    }

    private ApplicationDbContext Db() => new(_options, _tenant);

    [Fact]
    public async Task A_breakdown_moves_the_runs_to_the_spare_and_the_queue_to_the_nearest_routes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fleet = await SeedAsync(cancellationToken);

        await using (var db = Db())
        {
            var handler = new ReplaceVehicleCommandHandler(db, _tenant, TimeProvider.System);
            var result = await handler.Handle(new ReplaceVehicleCommand(fleet.Van, new ReplaceVehicleRequest
            {
                Reason = "Quebra do câmbio",
                MarkOutOfService = true,
                SubstituteVehicleId = fleet.Spare,
                OrderMoves = [new OrderMoveRequest { OrderId = fleet.QueuedInWest, VehicleId = fleet.Spare }]
            }), cancellationToken);

            result.RunsMoved.ShouldBe(1);
            result.OrdersMoved.ShouldBe(2);
        }

        await using var check = Db();
        var run = await check.Deliveries.SingleAsync(cancellationToken);
        run.VehicleId.ShouldBe(fleet.Spare);
        run.PreviousVehicleId.ShouldBe(fleet.Van);
        run.VehicleChangeReason.ShouldBe("Quebra do câmbio");

        var orders = await check.Orders.ToDictionaryAsync(o => o.Id, cancellationToken);
        orders[fleet.OnTheRoad].VehicleId.ShouldBe(fleet.Spare);

        // Sent to the spare by staff: a choice the rule would not make, so it sticks.
        orders[fleet.QueuedInWest].VehicleId.ShouldBe(fleet.Spare);
        orders[fleet.QueuedInWest].VehicleAssignedManually.ShouldBeTrue();

        // Left out of the moves: the nearest route in service that is not a spare (the truck), chosen automatically.
        orders[fleet.QueuedElsewhere].VehicleId.ShouldBe(fleet.Truck);
        orders[fleet.QueuedElsewhere].VehicleAssignedManually.ShouldBeFalse();

        var vehicles = await check.Vehicles.ToDictionaryAsync(v => v.Id, cancellationToken);
        vehicles[fleet.Van].IsInService.ShouldBeFalse();
        vehicles[fleet.Van].DriverId.ShouldBeNull();
        vehicles[fleet.Spare].DriverId.ShouldBe(fleet.Carlos);
    }

    [Fact]
    public async Task Orders_moved_to_the_nearest_route_go_back_when_the_vehicle_returns()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fleet = await SeedAsync(cancellationToken);

        await using (var db = Db())
        {
            await new ReplaceVehicleCommandHandler(db, _tenant, TimeProvider.System).Handle(new ReplaceVehicleCommand(fleet.Van, new ReplaceVehicleRequest
            {
                Reason = "Pneu furado",
                SubstituteVehicleId = fleet.Spare,
                OrderMoves =
                [
                    new OrderMoveRequest { OrderId = fleet.QueuedInWest, VehicleId = fleet.Truck },
                    new OrderMoveRequest { OrderId = fleet.QueuedElsewhere, VehicleId = fleet.Truck }
                ]
            }), cancellationToken);
        }

        await using (var check = Db())
        {
            // The truck is the nearest route left: the rule's own choice, so the orders stay automatic
            // (even the one staff had pinned to the broken van).
            var orders = await check.Orders.ToDictionaryAsync(o => o.Id, cancellationToken);
            orders[fleet.QueuedInWest].VehicleId.ShouldBe(fleet.Truck);
            orders[fleet.QueuedInWest].VehicleAssignedManually.ShouldBeFalse();
            orders[fleet.QueuedElsewhere].VehicleAssignedManually.ShouldBeFalse();
        }

        await using (var db = Db())
        {
            await new ReturnVehicleToServiceCommandHandler(db).Handle(new ReturnVehicleToServiceCommand(fleet.Van), cancellationToken);
        }

        await using (var db = Db())
        {
            await new DistributeOrdersCommandHandler(db, _tenant).Handle(
                new DistributeOrdersCommand(new DistributeOrdersRequest { Reassign = true }), cancellationToken);
        }

        await using var after = Db();
        var spread = await after.Orders.ToDictionaryAsync(o => o.Id, cancellationToken);
        spread[fleet.QueuedInWest].VehicleId.ShouldBe(fleet.Van);
        spread[fleet.QueuedElsewhere].VehicleId.ShouldBe(fleet.Truck);
    }

    [Fact]
    public async Task A_run_needs_a_substitute_when_the_vehicle_has_one_on_the_road()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fleet = await SeedAsync(cancellationToken);

        await using var db = Db();
        var handler = new ReplaceVehicleCommandHandler(db, _tenant, TimeProvider.System);

        await Should.ThrowAsync<RequestValidationException>(() => handler.Handle(
            new ReplaceVehicleCommand(fleet.Van, new ReplaceVehicleRequest { Reason = "Quebra" }), cancellationToken));
    }

    [Fact]
    public async Task Moving_a_driver_to_a_vehicle_with_a_driver_swaps_them_and_their_runs()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fleet = await SeedAsync(cancellationToken);

        // João drives the truck, which has a planned run.
        await using (var db = Db())
        {
            var joao = new Driver { UserId = Guid.NewGuid(), Name = "João" };
            db.Drivers.Add(joao);
            var truck = await db.Vehicles.SingleAsync(v => v.Id == fleet.Truck, cancellationToken);
            truck.AssignDriver(joao);
            var order = await db.Orders.SingleAsync(o => o.Id == fleet.QueuedElsewhere, cancellationToken);
            var planned = Delivery.Plan("E00002", joao, truck, Now.AddHours(2), [order.Id], null);
            order.AssignToDelivery(planned.Id, truck.Id);
            db.Deliveries.Add(planned);
            await db.SaveChangesAsync(cancellationToken);
            fleet = fleet with { Joao = joao.Id };
        }

        await using (var db = Db())
        {
            await new AssignDriverCommandHandler(db).Handle(
                new AssignDriverCommand(new AssignDriverRequest { DriverId = fleet.Carlos, VehicleId = fleet.Truck }), cancellationToken);
        }

        await using (var check = Db())
        {
            var vehicles = await check.Vehicles.ToDictionaryAsync(v => v.Id, cancellationToken);
            vehicles[fleet.Truck].DriverId.ShouldBe(fleet.Carlos);
            vehicles[fleet.Van].DriverId.ShouldBe(fleet.Joao);

            var runs = await check.Deliveries.ToDictionaryAsync(d => d.Number, cancellationToken);
            runs["E00001"].DriverId.ShouldBe(fleet.Joao!.Value);
            runs["E00002"].DriverId.ShouldBe(fleet.Carlos);
        }

        // The van is on the road: João cannot simply leave it without anyone at the wheel.
        await using (var db = Db())
        {
            await Should.ThrowAsync<DomainException>(() => new AssignDriverCommandHandler(db).Handle(
                new AssignDriverCommand(new AssignDriverRequest { DriverId = fleet.Joao!.Value, VehicleId = null }), cancellationToken));
        }
    }

    // ------------------------------------------------------------ data

    private sealed record Fleet(Guid Van, Guid Truck, Guid Spare, Guid Carlos, Guid OnTheRoad, Guid QueuedInWest, Guid QueuedElsewhere, Guid? Joao = null);

    /// <summary>
    /// Carlos drives the van (west area) on a run in progress with one order; the van also has two orders in its
    /// queue, one in its area and one in the south (the truck's area). A spare truck has no area.
    /// </summary>
    private async Task<Fleet> SeedAsync(CancellationToken cancellationToken)
    {
        await using var db = Db();

        var carlos = new Driver { UserId = Guid.NewGuid(), Name = "Carlos" };
        var van = new Vehicle { Plate = "ABC1D23", Type = VehicleType.Van };
        van.SetCoverage(West, [], []);
        van.AssignDriver(carlos);
        var truck = new Vehicle { Plate = "XYZ9K87", Type = VehicleType.Truck };
        truck.SetCoverage(South, [], []);
        var spare = new Vehicle { Plate = "RES4E56", Type = VehicleType.Truck, IsReserve = true };

        var customer = new Customer { Name = "Cliente" };
        var onTheRoad = ConfirmedOrder("000001", customer, -23.5617, -46.6827);
        var inWest = ConfirmedOrder("000002", customer, -23.5560, -46.6915);
        var inSouth = ConfirmedOrder("000003", customer, -23.6009, -46.6627);
        inWest.AssignVehicle(van.Id, manual: false);
        inSouth.AssignVehicle(van.Id, manual: true);

        var run = Delivery.Plan("E00001", carlos, van, Now, [onTheRoad.Id], null);
        onTheRoad.AssignToDelivery(run.Id, van.Id);
        run.Start(Now);
        onTheRoad.MarkOutForDelivery(run.Id, Now, "Carlos");

        db.Drivers.Add(carlos);
        db.Vehicles.AddRange(van, truck, spare);
        db.Customers.Add(customer);
        db.Orders.AddRange(onTheRoad, inWest, inSouth);
        db.Deliveries.Add(run);
        await db.SaveChangesAsync(cancellationToken);

        return new Fleet(van.Id, truck.Id, spare.Id, carlos.Id, onTheRoad.Id, inWest.Id, inSouth.Id);
    }

    private static Order ConfirmedOrder(string number, Customer customer, double latitude, double longitude)
    {
        var address = new Address { ZipCode = "05402000", Street = "Rua Teodoro Sampaio", Number = "1500", District = "Pinheiros", City = "São Paulo", State = "SP" };
        address.SetLocation(new GeoPoint(latitude, longitude), LocationAccuracy.Exact);

        var order = Order.Create(number, TrackingCodeGenerator.New(), customer, OrderChannel.Backoffice, PaymentTiming.OnDelivery,
            PaymentMethod.Cash, address, null, Now, "teste");
        order.AddItem(Guid.NewGuid(), "Produto", null, UnitOfMeasure.Unit, 10m, 1);
        order.EnsureReadyToPlace();
        order.Confirm(Now, "teste");
        return order;
    }

    private sealed class TestUser : ICurrentUser
    {
        public Guid? UserId => null;
        public string? Name => "test";
        public bool IsAuthenticated => false;
        public IReadOnlyCollection<string> Roles => [];
        public bool IsInRole(string role) => false;
    }
}
