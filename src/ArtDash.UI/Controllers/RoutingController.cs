using ArtDash.Application.Features.Geocoding;
using ArtDash.Application.Features.Routing;
using ArtDash.Shared.Contracts.Deliveries;
using Microsoft.AspNetCore.RateLimiting;

namespace ArtDash.UI.Controllers;

/// <summary>Vehicle routes: which vehicle takes each order, and the visiting order of a run (staff).</summary>
[Route(ApiRoutes.Routing)]
[Authorize(Roles = AppRoles.Staff)]
public sealed class RoutingController(ISender sender) : ApiControllerBase
{
    [HttpGet("settings")]
    public Task<RoutingSettingsDto> GetSettings(CancellationToken cancellationToken) =>
        sender.Send(new GetRoutingSettingsQuery(), cancellationToken);

    [HttpPut("settings")]
    [Authorize(Roles = AppRoles.Admin)]
    public async Task<IActionResult> UpdateSettings(RoutingSettingsDto request, CancellationToken cancellationToken)
    {
        await sender.Send(new UpdateRoutingSettingsCommand(request), cancellationToken);
        return NoContent();
    }

    /// <summary>Puts the orders waiting for delivery on the nearest routes (manual choices are kept).</summary>
    [HttpPost("distribute")]
    public Task<DistributeOrdersResultDto> Distribute(DistributeOrdersRequest request, CancellationToken cancellationToken) =>
        sender.Send(new DistributeOrdersCommand(request), cancellationToken);

    /// <summary>Every vehicle for one order, best first, with the distance to its route.</summary>
    [HttpGet("orders/{orderId:guid}/options")]
    public Task<OrderRouteOptionsDto> OrderOptions(Guid orderId, CancellationToken cancellationToken) =>
        sender.Send(new GetOrderRouteOptionsQuery(orderId), cancellationToken);

    [HttpPut("orders/{orderId:guid}/vehicle")]
    public async Task<IActionResult> AssignOrderVehicle(Guid orderId, AssignOrderVehicleRequest request, CancellationToken cancellationToken)
    {
        await sender.Send(new AssignOrderVehicleCommand(orderId, request), cancellationToken);
        return NoContent();
    }

    /// <summary>A visiting order for the given orders, starting at the store.</summary>
    [HttpPost("sequence")]
    public Task<SequenceSuggestionDto> Sequence(SequenceRequest request, CancellationToken cancellationToken) =>
        sender.Send(new SuggestSequenceQuery(request), cancellationToken);
}

/// <summary>Finds an address on the map (the address forms). 404 when it was not found with confidence.</summary>
[Route(ApiRoutes.Geocoding)]
[Authorize]
[EnableRateLimiting(RateLimitPolicies.Geocoding)]
public sealed class GeocodingController(ISender sender) : ApiControllerBase
{
    [HttpGet]
    public async Task<ActionResult<GeocodeResultDto>> Find([FromQuery] AddressDto address, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GeocodeAddressQuery(address), cancellationToken);
        return result is null ? NotFound() : result;
    }
}
