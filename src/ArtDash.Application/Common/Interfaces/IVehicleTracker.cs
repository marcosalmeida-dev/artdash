namespace ArtDash.Application.Common.Interfaces;

/// <summary>
/// Vehicle tracker provider (BMS Rastreamento). Credentials are per tenant, so they are passed on every
/// call; the adapter logs in and keeps the session token. Any failure — network, refused login, error
/// status — throws <see cref="ExternalServiceException"/> with a message fit for the user.
/// </summary>
public interface IVehicleTracker
{
    /// <summary>Vehicles the credential may see (used to test the connection).</summary>
    Task<IReadOnlyList<TrackerVehicleReading>> GetVehiclesAsync(TrackerCredentials credentials, CancellationToken cancellationToken);

    /// <summary>Last position of every vehicle of the credential. The provider caches it for 3 minutes.</summary>
    Task<IReadOnlyList<TrackerVehicleReading>> GetLastPositionsAsync(TrackerCredentials credentials, CancellationToken cancellationToken);

    /// <summary>
    /// The next block of the provider's online queue: positions reported today that this credential has
    /// not read yet. An empty answer does not mean the queue is empty — keep polling.
    /// </summary>
    Task<IReadOnlyList<TrackerVehicleReading>> GetNewPositionsAsync(TrackerCredentials credentials, CancellationToken cancellationToken);

    /// <summary>Position history of one vehicle (at most one day per call; never poll it in short intervals).</summary>
    Task<IReadOnlyList<TrackerPositionReading>> GetHistoryAsync(
        TrackerCredentials credentials,
        string trackerVehicleId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken);
}

/// <summary>Tracker account of a tenant, password already in clear text.</summary>
public sealed record TrackerCredentials(Guid TenantId, string Username, string Password, string? AppId);

/// <summary>A vehicle as reported by the tracker, with the positions that came with it (possibly none).</summary>
public sealed record TrackerVehicleReading(
    string TrackerId,
    string? Plate,
    string? Description,
    string? Fleet,
    string? DriverName,
    IReadOnlyList<TrackerPositionReading> Positions)
{
    /// <summary>The newest position that can be drawn on a map.</summary>
    public TrackerPositionReading? Latest => Positions.Where(p => p.IsUsable).MaxBy(p => p.RecordedAt);
}

/// <param name="RecordedAt">When the device took the fix (UTC).</param>
/// <param name="IsValid">The device reported a valid GPS fix.</param>
public sealed record TrackerPositionReading(
    double Latitude,
    double Longitude,
    double? SpeedKmh,
    double? Heading,
    DateTime RecordedAt,
    bool? Ignition,
    string? Address,
    string? DriverName,
    string? EventName,
    bool IsValid)
{
    /// <summary>A valid fix with real coordinates (devices without a fix report 0,0).</summary>
    public bool IsUsable =>
        IsValid &&
        Latitude is >= -90 and <= 90 &&
        Longitude is >= -180 and <= 180 &&
        !(Math.Abs(Latitude) < 0.0001 && Math.Abs(Longitude) < 0.0001);
}
