using System.Text.Json;
using ArtDash.Domain.Common;
using ArtDash.Domain.Customers;
using ArtDash.Domain.Deliveries;
using ArtDash.Domain.Orders;
using ArtDash.Infrastructure.Geocoding;
using ArtDash.Infrastructure.MultiTenancy;
using ArtDash.Infrastructure.Persistence;
using ArtDash.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace ArtDash.Infrastructure.Tests;

/// <summary>Geocoding answers we trust (or not) and the persistence of vehicle routes.</summary>
public sealed class RoutingInfrastructureTests
{
    private static Address Paulista() => new()
    {
        ZipCode = "01310100",
        Street = "Avenida Paulista",
        Number = "1000",
        District = "Bela Vista",
        City = "São Paulo",
        State = "SP"
    };

    private static JsonElement Result(int rank, string city = "São Paulo", string state = "BR-SP", string? houseNumber = "1000",
        string road = "Avenida Paulista", string? postcode = null) =>
        JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["lat"] = "-23.5653",
            ["lon"] = "-46.6519",
            ["place_rank"] = rank,
            ["display_name"] = "Avenida Paulista, 1000, São Paulo",
            ["address"] = new Dictionary<string, string?>
            {
                ["house_number"] = houseNumber,
                ["road"] = road,
                ["postcode"] = postcode,
                ["city"] = city,
                ["ISO3166-2-lvl4"] = state
            }
        })).RootElement;

    [Fact]
    public void A_house_in_the_right_city_is_an_exact_match()
    {
        var match = NominatimResults.Evaluate(Result(30), Paulista());

        match.ShouldNotBeNull();
        match.Accuracy.ShouldBe(LocationAccuracy.Exact);
        match.Point.Latitude.ShouldBe(-23.5653);
    }

    [Theory]
    [InlineData(30, null, LocationAccuracy.Street)]
    [InlineData(26, null, LocationAccuracy.Street)]
    [InlineData(20, null, LocationAccuracy.District)]
    public void Coarser_results_say_how_approximate_they_are(int rank, string? houseNumber, LocationAccuracy accuracy) =>
        NominatimResults.Evaluate(Result(rank, houseNumber: houseNumber), Paulista())!.Accuracy.ShouldBe(accuracy);

    [Fact]
    public void A_city_level_result_is_not_a_position()
    {
        // Pinning the whole city's centre is how orders ended up in the wrong neighbourhood.
        NominatimResults.Evaluate(Result(16, houseNumber: null), Paulista()).ShouldBeNull();
    }

    [Fact]
    public void Results_in_another_city_or_state_are_rejected()
    {
        NominatimResults.Evaluate(Result(30, city: "Santo André"), Paulista()).ShouldBeNull();
        NominatimResults.Evaluate(Result(30, state: "BR-RJ"), Paulista()).ShouldBeNull();

        // Accents and case do not matter.
        NominatimResults.Evaluate(Result(30, city: "SAO PAULO"), Paulista()).ShouldNotBeNull();
    }

    [Fact]
    public void The_first_trustworthy_result_is_picked()
    {
        var results = JsonDocument.Parse($"[{Result(30, city: "Guarulhos").GetRawText()},{Result(26).GetRawText()}]").RootElement;

        NominatimResults.Pick(results, Paulista(), LocationAccuracy.Street)!.Accuracy.ShouldBe(LocationAccuracy.Street);
        NominatimResults.Pick(results, Paulista(), LocationAccuracy.Exact).ShouldBeNull();
    }

    [Theory]
    [InlineData("R. Augusta", "Rua Augusta")]
    [InlineData("Av Paulista", "Avenida Paulista")]
    [InlineData("al.  Santos", "Alameda Santos")]
    [InlineData("Rua Augusta", "Rua Augusta")]
    [InlineData("Paulista", "Paulista")]
    public void Street_abbreviations_are_expanded(string typed, string expected) =>
        AddressText.ExpandStreet(typed).ShouldBe(expected);

    [Theory]
    [InlineData("S/N", null)]
    [InlineData("sn", null)]
    [InlineData("0", null)]
    [InlineData(" 120 ", "120")]
    [InlineData("120-A", "120-A")]
    public void Missing_numbers_are_recognized(string typed, string? expected) =>
        AddressText.CleanNumber(typed).ShouldBe(expected);

    [Theory]
    [InlineData("Rua Desembargador Arno Hoeschel", "Rua Desembargador Arno Hoeschl", false, true)]
    [InlineData("Rua Desembargador Arno Hoeschel", "R. Des. Arno Hoeschl", false, false)]
    [InlineData("Rua João Silveira", "Rua Joao Silva", false, false)]
    [InlineData("Rua João Silveira", "Rua Joao Silva", true, true)]
    [InlineData("Rua Vereador Hélio Hoeschl", "Rua Desembargador Arno Hoeschl", true, false)]
    [InlineData("AVENIDA PAULISTA", "Avenida Paulista", false, true)]
    public void Streets_spelled_a_little_differently_are_the_same_street(string found, string typed, bool sameZip, bool similar) =>
        AddressText.SimilarStreet(found, typed, sameZip).ShouldBe(similar);

    [Theory]
    [InlineData("Rua Desembargador Arno Hoeschl", "Rua Desembargador Arno")]
    [InlineData("Avenida Brigadeiro Faria", "Avenida Brigadeiro")]
    [InlineData("Rua da Paz", null)]
    [InlineData("Rua Augusta", null)]
    public void The_last_word_is_left_out_only_when_enough_remains(string street, string? expected) =>
        AddressText.WithoutLastWord(street).ShouldBe(expected);

    [Fact]
    public void A_road_spelled_differently_is_found_on_the_same_street()
    {
        // The Correios write "Hoeschl", OpenStreetMap "Hoeschel": the CEP centre was ~1 km away.
        var address = new Address
        {
            ZipCode = "88015620", Street = "Rua Desembargador Arno Hoeschl", Number = "255", District = "Centro",
            City = "Florianópolis", State = "SC"
        };
        var results = JsonDocument.Parse(
            $"[{Result(26, "Florianópolis", "BR-SC", null, "Rua Vereador Hélio Hoeschl").GetRawText()}," +
            $"{Result(26, "Florianópolis", "BR-SC", null, "Rua Desembargador Arno Hoeschel", "88015-620").GetRawText()}]").RootElement;

        var found = NominatimResults.PickSimilarStreet(results, address, address.Street);

        found.ShouldNotBeNull();
        found.Value.Road.ShouldBe("Rua Desembargador Arno Hoeschel");
        found.Value.Match.Accuracy.ShouldBe(LocationAccuracy.Street);
    }

    [Fact]
    public void States_are_searched_by_name() => AddressText.StateName("sp").ShouldBe("São Paulo");

    [Fact]
    public void The_sql_server_model_has_the_route_columns()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelValidation;Integrated Security=True;TrustServerCertificate=True")
            .Options;
        using var db = new ApplicationDbContext(options, new CurrentTenant());

        var script = db.Database.GenerateCreateScript();

        script.ShouldContain("[CoverageArea] nvarchar(max)");
        script.ShouldContain("[CoverageDistricts] nvarchar(max)");
        script.ShouldContain("[OutOfServiceSince] datetime2");
        script.ShouldContain("[VehicleAssignedManually] bit");
        script.ShouldContain("[DeliveryAddress_Accuracy] int");
        script.ShouldContain("[Routing_TieToleranceKm] float");
        script.ShouldContain("[PreviousVehicleId] uniqueidentifier");
    }

    [Fact]
    public async Task A_vehicle_route_and_an_order_vehicle_survive_reloading()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tenant = new CurrentTenant();
        tenant.Set(Guid.NewGuid(), "test");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;

        var driver = new Driver { UserId = Guid.NewGuid(), Name = "Carlos", TenantId = tenant.Id!.Value };
        var vehicle = new Vehicle { Plate = "ABC1D23", Type = VehicleType.Truck, TenantId = tenant.Id!.Value, IsReserve = true };
        vehicle.SetCoverage(
            [new GeoPoint(-23.555, -46.665), new GeoPoint(-23.555, -46.645), new GeoPoint(-23.575, -46.645)],
            ["Moema", "Itaim Bibi"],
            ["045"]);
        vehicle.AssignDriver(driver);
        vehicle.MarkOutOfService("Quebra", new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc));

        var customer = new Customer { Name = "Cliente", TenantId = tenant.Id!.Value };
        var address = Paulista();
        address.SetLocation(new GeoPoint(-23.5653, -46.6519), LocationAccuracy.Manual);
        var order = Order.Create("000001", "CODE123456", customer, OrderChannel.Backoffice, PaymentTiming.OnDelivery,
            PaymentMethod.Cash, address, null, DateTime.UtcNow, "test");
        order.TenantId = tenant.Id!.Value;
        order.AssignVehicle(vehicle.Id, manual: true);

        await using (var db = new ApplicationDbContext(options, tenant))
        {
            db.Drivers.Add(driver);
            db.Vehicles.Add(vehicle);
            db.Customers.Add(customer);
            db.Orders.Add(order);
            await db.SaveChangesAsync(cancellationToken);
        }

        await using var reloaded = new ApplicationDbContext(options, tenant);
        var storedVehicle = await reloaded.Vehicles.Include(v => v.Driver).SingleAsync(cancellationToken);
        var storedOrder = await reloaded.Orders.SingleAsync(cancellationToken);

        storedVehicle.CoverageArea.ShouldBe(vehicle.CoverageArea);
        storedVehicle.CoverageDistricts.ShouldBe(["Moema", "Itaim Bibi"]);
        storedVehicle.CoverageZipRanges.ShouldBe(["04500000-04599999"]);
        storedVehicle.Driver!.Name.ShouldBe("Carlos");
        storedVehicle.IsInService.ShouldBeFalse();
        storedVehicle.IsReserve.ShouldBeTrue();

        storedOrder.VehicleId.ShouldBe(vehicle.Id);
        storedOrder.VehicleAssignedManually.ShouldBeTrue();
        storedOrder.DeliveryAddress.Accuracy.ShouldBe(LocationAccuracy.Manual);
    }
}
