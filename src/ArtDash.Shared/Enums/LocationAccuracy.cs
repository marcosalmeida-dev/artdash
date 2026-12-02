namespace ArtDash.Shared.Enums;

/// <summary>How much an address's map position can be trusted.</summary>
public enum LocationAccuracy
{
    /// <summary>Placed by a person on the map: the most reliable.</summary>
    Manual = 1,

    /// <summary>Geocoded down to the house number.</summary>
    Exact = 2,

    /// <summary>Geocoded to the street, without the number (somewhere along it).</summary>
    Street = 3,

    /// <summary>Only the district was found: an approximate pin that should be adjusted.</summary>
    District = 4
}
