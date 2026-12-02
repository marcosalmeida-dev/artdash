using ArtDash.Shared.Enums;

namespace ArtDash.Shared.Contracts.Tracking;

/// <summary>
/// Admin form for the vehicle tracker integration (BMS Rastreamento, apiv1.1gps.com.br). The password is
/// write-only: the API returns it empty and reports only whether one is stored; sending an empty value
/// keeps the stored one.
/// </summary>
public sealed class TrackerSettingsDto
{
    public bool Enabled { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public bool HasPassword { get; set; }

    /// <summary>Application id issued by BMS for API access (sent in the login handshake).</summary>
    public string? AppId { get; set; }

    /// <summary>How often the online queue ("dados novos") is read, in seconds.</summary>
    public int PollingIntervalSeconds { get; set; } = 30;

    /// <summary>Tracker positions also move the vehicles of delivery runs in progress (and the customers' tracking page).</summary>
    public bool FeedDeliveries { get; set; } = true;

    /// <summary>A vehicle without a position for this long is shown as offline.</summary>
    public int OfflineAfterMinutes { get; set; } = 30;
}

/// <summary>Result of "test connection": login plus the vehicle list of the credential.</summary>
public sealed record TrackerConnectionTestDto(bool Success, string Message, int VehicleCount);

/// <summary>A vehicle of the tracker account with its last known position.</summary>
public sealed record TrackedVehicleDto
{
    /// <summary>The vehicle id in the tracker (BMS "veiculo.id").</summary>
    public string TrackerId { get; init; } = string.Empty;

    public string? Plate { get; init; }
    public string? Description { get; init; }
    public string? Fleet { get; init; }

    public double? Latitude { get; init; }
    public double? Longitude { get; init; }
    public double? SpeedKmh { get; init; }
    public double? Heading { get; init; }
    public bool? Ignition { get; init; }

    /// <summary>When the device took the last position (UTC).</summary>
    public DateTime? RecordedAt { get; init; }

    public string? Address { get; init; }
    public string? EventName { get; init; }

    /// <summary>Driver identified by the tracker (iButton/RFID), when there is one.</summary>
    public string? TrackerDriverName { get; init; }

    /// <summary>The ArtDash vehicle linked to this tracker (by tracker id or by plate).</summary>
    public Guid? VehicleId { get; init; }

    public VehicleType? VehicleType { get; init; }

    /// <summary>Name of the ArtDash vehicle ("Caminhão 03").</summary>
    public string? VehicleName { get; init; }

    public string? VehicleModel { get; init; }

    /// <summary>The delivery run in progress with this vehicle, if any.</summary>
    public Guid? DeliveryId { get; init; }

    public string? DeliveryNumber { get; init; }

    /// <summary>Driver of the run in progress or, without one, the driver linked to the vehicle in ArtDash.</summary>
    public string? DriverName { get; init; }

    public bool HasPosition => Latitude is not null && Longitude is not null;

    public TrackerVehicleStatus StatusAt(DateTime utcNow, int offlineAfterMinutes)
    {
        if (RecordedAt is not { } at || !HasPosition || utcNow - at > TimeSpan.FromMinutes(Math.Max(1, offlineAfterMinutes)))
        {
            return TrackerVehicleStatus.Offline;
        }

        if (SpeedKmh is > TrackerDefaults.StoppedBelowKmh)
        {
            return TrackerVehicleStatus.Moving;
        }

        return Ignition == false ? TrackerVehicleStatus.Parked : TrackerVehicleStatus.Idle;
    }
}

/// <summary>The whole tracked fleet of the tenant (live fleet page).</summary>
public sealed record TrackerFleetDto
{
    /// <summary>False when the integration is off or has no credentials: the page explains how to set it up.</summary>
    public bool Configured { get; init; }

    public int OfflineAfterMinutes { get; init; } = 30;

    /// <summary>Last successful read from the tracker (UTC).</summary>
    public DateTime? SyncedAt { get; init; }

    /// <summary>Last error talking to the tracker, cleared by the next successful read.</summary>
    public string? LastError { get; init; }

    public IReadOnlyList<TrackedVehicleDto> Vehicles { get; init; } = [];
}

/// <summary>Pushed to staff whenever the tracker reports new positions (only the vehicles that changed).</summary>
public sealed record TrackerUpdateMessage(IReadOnlyList<TrackedVehicleDto> Vehicles, DateTime SyncedAt);

public static class TrackerDefaults
{
    /// <summary>Below this speed (km/h) a vehicle counts as stopped (GPS drift).</summary>
    public const double StoppedBelowKmh = 3;

    public const int MinPollingSeconds = 10;
    public const int MaxPollingSeconds = 600;
}
