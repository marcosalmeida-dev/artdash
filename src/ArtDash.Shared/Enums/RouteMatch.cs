namespace ArtDash.Shared.Enums;

/// <summary>Why an order fits a vehicle's route (the assignment and transfer suggestions explain themselves).</summary>
public enum RouteMatch
{
    /// <summary>Nothing to compare: the order has no position and matches no district, city or CEP range.</summary>
    None = 0,

    /// <summary>Inside the vehicle's coverage area drawn on the map.</summary>
    InsideArea = 1,

    /// <summary>The district or the city is in the vehicle's list.</summary>
    District = 2,

    /// <summary>The CEP is in one of the vehicle's ranges.</summary>
    ZipRange = 3,

    /// <summary>Outside the area, at the given distance from its edge.</summary>
    NearArea = 4,

    /// <summary>Near the stops the vehicle already has (no area, or the stops are closer).</summary>
    NearRoute = 5
}
