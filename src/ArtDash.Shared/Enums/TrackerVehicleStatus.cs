namespace ArtDash.Shared.Enums;

/// <summary>What a vehicle seen by the tracker (BMS) is doing, derived from its last position.</summary>
public enum TrackerVehicleStatus
{
    /// <summary>Recent position with speed above the stop threshold.</summary>
    Moving = 1,

    /// <summary>Recent position, stopped with the ignition on (or unknown).</summary>
    Idle = 2,

    /// <summary>Recent position with the ignition off.</summary>
    Parked = 3,

    /// <summary>No position for longer than the tenant's offline threshold.</summary>
    Offline = 4
}
