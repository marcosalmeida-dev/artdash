using ArtDash.Application.Features.Tracking;
using ArtDash.Shared.Contracts.Deliveries;
using ArtDash.Shared.Contracts.Tracking;

namespace ArtDash.UI.Controllers;

/// <summary>
/// The vehicle tracker (BMS Rastreamento) fleet, independent of delivery runs: every vehicle of the tenant's
/// tracker account with its last position. Live changes are pushed by the hub (<c>TrackerUpdated</c>).
/// </summary>
[Route(ApiRoutes.Tracker)]
[Authorize(Roles = AppRoles.Staff)]
public sealed class TrackerController(ISender sender) : ApiControllerBase
{
    /// <summary>Every tracker vehicle with its last position and, when linked, the ArtDash vehicle and run in progress.</summary>
    [HttpGet("fleet")]
    public Task<TrackerFleetDto> Fleet(CancellationToken cancellationToken) =>
        sender.Send(new GetTrackerFleetQuery(), cancellationToken);

    /// <summary>
    /// The path of one tracker vehicle on a local day (<c>date=yyyy-MM-dd</c>, today by default). Answers from a
    /// 3-minute cache: the provider blocks credentials that poll its history.
    /// </summary>
    [HttpGet("vehicles/{trackerId}/trail")]
    public Task<IReadOnlyList<TrailPointDto>> Trail(string trackerId, [FromQuery] DateTime? date, CancellationToken cancellationToken) =>
        sender.Send(new GetTrackerTrailQuery(trackerId, date), cancellationToken);
}
