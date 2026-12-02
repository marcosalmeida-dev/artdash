using ArtDash.Application.Features.Loyalty;
using ArtDash.Shared.Contracts.Loyalty;

namespace ArtDash.UI.Controllers;

/// <summary>
/// Loyalty (points) programs: admin only. The customer's own score is at <c>GET api/me/loyalty</c>.
/// </summary>
[Route(ApiRoutes.Loyalty)]
[Authorize(Roles = AppRoles.Admin)]
public sealed class LoyaltyController(ISender sender) : ApiControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<LoyaltyProgramDto>> List(CancellationToken cancellationToken) =>
        sender.Send(new GetLoyaltyProgramsQuery(), cancellationToken);

    [HttpGet("{id:guid}")]
    public Task<LoyaltyProgramDto> Get(Guid id, CancellationToken cancellationToken) =>
        sender.Send(new GetLoyaltyProgramQuery(id), cancellationToken);

    [HttpPost]
    public async Task<ActionResult<Guid>> Create(SaveLoyaltyProgramRequest request, CancellationToken cancellationToken)
    {
        var id = await sender.Send(new CreateLoyaltyProgramCommand(request), cancellationToken);
        return CreatedWithId(nameof(Get), id);
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, SaveLoyaltyProgramRequest request, CancellationToken cancellationToken)
    {
        await sender.Send(new UpdateLoyaltyProgramCommand(id, request), cancellationToken);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        await sender.Send(new DeleteLoyaltyProgramCommand(id), cancellationToken);
        return NoContent();
    }

    /// <summary>Every customer with points in the program, best score first.</summary>
    [HttpGet("{id:guid}/standings")]
    public Task<IReadOnlyList<LoyaltyStandingDto>> Standings(Guid id, CancellationToken cancellationToken) =>
        sender.Send(new GetLoyaltyStandingsQuery(id), cancellationToken);

    /// <summary>The latest manual entries (credits and redemptions).</summary>
    [HttpGet("{id:guid}/adjustments")]
    public Task<IReadOnlyList<LoyaltyAdjustmentDto>> Adjustments(Guid id, CancellationToken cancellationToken) =>
        sender.Send(new GetLoyaltyAdjustmentsQuery(id), cancellationToken);

    /// <summary>Credits (positive) or redeems/corrects (negative) a customer's points.</summary>
    [HttpPost("{id:guid}/adjustments")]
    public async Task<IActionResult> Adjust(Guid id, AdjustLoyaltyPointsRequest request, CancellationToken cancellationToken)
    {
        await sender.Send(new AdjustLoyaltyPointsCommand(id, request), cancellationToken);
        return NoContent();
    }
}
