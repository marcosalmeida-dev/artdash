using System.Collections.Concurrent;
using ArtDash.Application.Features.Routing;
using Microsoft.Extensions.Logging;

namespace ArtDash.Application.Features.Geocoding;

// Map positions of addresses. The address form asks for one on demand; a background worker fills in the
// positions still missing (orders placed without one, customers, the store) and puts the located orders on
// the nearest route. Everything goes through IGeocoder (Nominatim, structured search, city checked).

/// <summary>Finds an address on the map (the address forms' "Localizar no mapa"). Null: not found.</summary>
public sealed record GeocodeAddressQuery(AddressDto Address) : IQuery<GeocodeResultDto?>;

public sealed class GeocodeAddressQueryValidator : AbstractValidator<GeocodeAddressQuery>
{
    public GeocodeAddressQueryValidator()
    {
        RuleFor(x => x.Address.City).NotEmpty().MaximumLength(100).WithName("Cidade");
        RuleFor(x => x.Address.State).NotEmpty().MaximumLength(2).WithName("UF");
        RuleFor(x => x.Address.Street).MaximumLength(200);
        RuleFor(x => x.Address.Number).MaximumLength(20);
        RuleFor(x => x.Address.District).MaximumLength(100);
        RuleFor(x => x.Address.ZipCode).MaximumLength(9);
    }
}

internal sealed class GeocodeAddressQueryHandler(IGeocoder geocoder) : IQueryHandler<GeocodeAddressQuery, GeocodeResultDto?>
{
    public async Task<GeocodeResultDto?> Handle(GeocodeAddressQuery query, CancellationToken cancellationToken)
    {
        var match = await geocoder.GeocodeAsync(query.Address.ToDomain(), cancellationToken);
        return match is null
            ? null
            : new GeocodeResultDto(Math.Round(match.Point.Latitude, 6), Math.Round(match.Point.Longitude, 6), match.Accuracy, match.DisplayName);
    }
}

/// <summary>
/// One round of the geocoding worker for the current tenant: the store, open orders and customers without a
/// position, at most <see cref="MaxLookups"/> provider calls. Located orders go to the nearest route.
/// </summary>
public sealed record GeocodePendingAddressesCommand(int MaxLookups = 20) : ICommand<GeocodePendingResult>;

public sealed record GeocodePendingResult(int Located, int NotFound, bool MoreWaiting);

internal sealed class GeocodePendingAddressesCommandHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    IGeocoder geocoder,
    GeocodingMemory memory,
    TimeProvider clock,
    ILogger<GeocodePendingAddressesCommandHandler> logger)
    : ICommandHandler<GeocodePendingAddressesCommand, GeocodePendingResult>
{
    private const int BatchSize = 100;

    public async Task<GeocodePendingResult> Handle(GeocodePendingAddressesCommand command, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var now = clock.GetUtcNow().UtcDateTime;
        var budget = command.MaxLookups;
        var located = 0;
        var notFound = 0;

        async Task<GeocodeMatch?> LookUpAsync(Address address)
        {
            if (string.IsNullOrWhiteSpace(address.City) || memory.ShouldSkip(tenantId, address, now))
            {
                return null;
            }

            budget--;
            var match = await geocoder.GeocodeAsync(address, cancellationToken);
            if (match is null)
            {
                notFound++;
                memory.RememberFailure(tenantId, address, now);
            }

            return match;
        }

        // 1. The store: the starting point of every route and the centre of the maps.
        var tenant = await db.Tenants.FirstAsync(t => t.Id == tenantId, cancellationToken);
        if (!tenant.Address.HasCoordinates && !string.IsNullOrWhiteSpace(tenant.Address.Street) && budget > 0 &&
            await LookUpAsync(tenant.Address) is { } storeMatch)
        {
            var address = tenant.Address.Clone();
            address.SetLocation(storeMatch.Point, storeMatch.Accuracy);
            tenant.Address = address;
            located++;
        }

        // 2. Open orders: they are what the routes and the driver's map need.
        var orders = await db.Orders
            .Where(o => o.DeliveryAddress.Latitude == null &&
                        o.Status != OrderStatus.Delivered && o.Status != OrderStatus.Cancelled)
            .OrderBy(o => o.PlacedAt)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        var customerIds = orders.Select(o => o.CustomerId).Distinct().ToList();
        var customers = await db.Customers
            .Where(c => customerIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, cancellationToken);

        var locatedOrders = new List<Order>();
        foreach (var order in orders)
        {
            customers.TryGetValue(order.CustomerId, out var customer);

            if (customer is { Address.HasCoordinates: true } && customer.Address.IsSamePlaceAs(order.DeliveryAddress))
            {
                order.LocateDeliveryAddress(new GeoPoint(customer.Address.Latitude!.Value, customer.Address.Longitude!.Value),
                    customer.Address.Accuracy ?? LocationAccuracy.Exact);
                locatedOrders.Add(order);
                continue;
            }

            if (budget <= 0)
            {
                continue;
            }

            if (await LookUpAsync(order.DeliveryAddress) is not { } match)
            {
                continue;
            }

            order.LocateDeliveryAddress(match.Point, match.Accuracy);
            locatedOrders.Add(order);

            // The next order of the same customer at the same place reuses it.
            if (customer is not null && !customer.Address.HasCoordinates && customer.Address.IsSamePlaceAs(order.DeliveryAddress))
            {
                var saved = customer.Address.Clone();
                saved.SetLocation(match.Point, match.Accuracy);
                customer.Address = saved;
            }
        }

        located += locatedOrders.Count;

        // 3. Customers: their next orders start with a position.
        if (budget > 0)
        {
            var pendingCustomers = await db.Customers
                .Where(c => c.IsActive && c.Address.Latitude == null && c.Address.Street != "" && c.Address.City != "")
                .OrderBy(c => c.Name)
                .Take(BatchSize)
                .ToListAsync(cancellationToken);

            foreach (var customer in pendingCustomers.Where(c => !c.Address.HasCoordinates))
            {
                if (budget <= 0)
                {
                    break;
                }

                if (await LookUpAsync(customer.Address) is { } match)
                {
                    var saved = customer.Address.Clone();
                    saved.SetLocation(match.Point, match.Accuracy);
                    customer.Address = saved;
                    located++;
                }
            }
        }

        if (located == 0 && notFound == 0)
        {
            return new GeocodePendingResult(0, 0, false);
        }

        await RouteAssignment.AutoAssignIfEnabledAsync(db, currentTenant, locatedOrders, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Geocoding located {Located} address(es), {NotFound} not found", located, notFound);
        return new GeocodePendingResult(located, notFound, budget <= 0);
    }
}

/// <summary>
/// Addresses the geocoder could not find, per tenant, so the worker does not ask for them on every round
/// (the provider allows one request per second). Retried after a while: someone may fix the address.
/// </summary>
internal sealed class GeocodingMemory
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromHours(6);
    private const int MaxEntries = 20_000;

    private readonly ConcurrentDictionary<string, DateTime> _failures = new();

    public bool ShouldSkip(Guid tenantId, Address address, DateTime now) =>
        _failures.TryGetValue(Key(tenantId, address), out var at) && now - at < RetryAfter;

    public void RememberFailure(Guid tenantId, Address address, DateTime now)
    {
        if (_failures.Count >= MaxEntries)
        {
            foreach (var stale in _failures.Where(f => now - f.Value >= RetryAfter).Select(f => f.Key).ToList())
            {
                _failures.TryRemove(stale, out _);
            }
        }

        _failures[Key(tenantId, address)] = now;
    }

    private static string Key(Guid tenantId, Address address) =>
        string.Join('|', tenantId.ToString("N"), Address.NormalizeZipCode(address.ZipCode), TextMatch.Normalize(address.Street),
            TextMatch.Normalize(address.Number), TextMatch.Normalize(address.District), TextMatch.Normalize(address.City),
            TextMatch.Normalize(address.State));
}
