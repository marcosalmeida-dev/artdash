namespace ArtDash.Shared.Enums;

/// <summary>Where a loyalty program stands today (derived from its validity window and the active switch).</summary>
public enum LoyaltyProgramStatus
{
    /// <summary>Not started yet: the validity window begins in the future.</summary>
    Scheduled = 1,

    /// <summary>Running: orders placed today earn points.</summary>
    Active = 2,

    /// <summary>The validity window is over.</summary>
    Ended = 3,

    /// <summary>Switched off by the store; no new points are shown or earned while paused.</summary>
    Paused = 4
}
