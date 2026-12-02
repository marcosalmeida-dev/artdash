namespace ArtDash.Application.Common.Interfaces;

/// <summary>
/// Finds the map position of a Brazilian address (OpenStreetMap Nominatim in production). Returns null when
/// nothing trustworthy was found: a result in another city, or coarser than the district, is not a match.
/// Never throws for provider failures (they are logged and reported as null).
/// </summary>
public interface IGeocoder
{
    Task<GeocodeMatch?> GeocodeAsync(Address address, CancellationToken cancellationToken);
}

public sealed record GeocodeMatch(GeoPoint Point, LocationAccuracy Accuracy, string? DisplayName);
