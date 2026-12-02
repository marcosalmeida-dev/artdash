using System.Text.Json.Serialization;
using ArtDash.Shared.Contracts.Common;
using ArtDash.Shared.Enums;

namespace ArtDash.Shared.Contracts.Deliveries;

/// <summary>A vehicle with its route: coverage area, current driver and what it carries now.</summary>
public sealed record VehicleDto
{
    public Guid Id { get; init; }
    public string Plate { get; init; } = string.Empty;
    public VehicleType Type { get; init; }
    public string? Name { get; init; }
    public string? Model { get; init; }
    public decimal? CapacityKg { get; init; }
    public bool IsActive { get; init; } = true;
    public string? Notes { get; init; }
    public string? TrackerId { get; init; }
    public bool IsReserve { get; init; }
    public string? Color { get; init; }

    /// <summary>The driver at the wheel now.</summary>
    public Guid? DriverId { get; init; }

    public string? DriverName { get; init; }

    /// <summary>Broken or in maintenance since (UTC). Null: in service.</summary>
    public DateTime? OutOfServiceSince { get; init; }

    public string? OutOfServiceReason { get; init; }

    public IReadOnlyList<GeoPointDto> CoverageArea { get; init; } = [];
    public IReadOnlyList<string> CoverageDistricts { get; init; } = [];

    /// <summary>CEP ranges as shown to people ("04000-000 a 04999-999").</summary>
    public IReadOnlyList<string> CoverageZipRanges { get; init; } = [];

    /// <summary>Orders on this vehicle's route not yet delivered or cancelled.</summary>
    public int OpenOrders { get; init; }

    /// <summary>The run on the road (or the next planned one).</summary>
    public Guid? ActiveDeliveryId { get; init; }

    public string? ActiveDeliveryNumber { get; init; }
    public DeliveryStatus? ActiveDeliveryStatus { get; init; }

    [JsonIgnore]
    public bool IsInService => IsActive && OutOfServiceSince is null;

    [JsonIgnore]
    public bool HasCoverage => CoverageArea.Count >= 3 || CoverageDistricts.Count > 0 || CoverageZipRanges.Count > 0;
}

public sealed class SaveVehicleRequest
{
    public string Plate { get; set; } = string.Empty;
    public VehicleType Type { get; set; } = VehicleType.Car;
    public string? Model { get; set; }
    public decimal? CapacityKg { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }

    /// <summary>
    /// Vehicle id in the tracker (BMS). Optional: without it the vehicle is linked to the tracker
    /// vehicle with the same plate.
    /// </summary>
    public string? TrackerId { get; set; }

    /// <summary>Optional name shown with the plate ("Caminhão 03", "Zona Sul").</summary>
    public string? Name { get; set; }

    /// <summary>Spare vehicle: never gets orders automatically, offered first when another one breaks down.</summary>
    public bool IsReserve { get; set; }

    /// <summary>Route colour on the maps (#RRGGBB).</summary>
    public string? Color { get; set; }

    /// <summary>Coverage polygon drawn on the map (empty, or 3 points or more).</summary>
    public List<GeoPointDto> CoverageArea { get; set; } = [];

    /// <summary>District or city names covered.</summary>
    public List<string> CoverageDistricts { get; set; } = [];

    /// <summary>CEP ranges: a prefix ("045") or "04000-000 a 04999-999".</summary>
    public List<string> CoverageZipRanges { get; set; } = [];

    public static SaveVehicleRequest From(VehicleDto dto) => new()
    {
        Plate = dto.Plate,
        Type = dto.Type,
        Model = dto.Model,
        CapacityKg = dto.CapacityKg,
        IsActive = dto.IsActive,
        Notes = dto.Notes,
        TrackerId = dto.TrackerId,
        Name = dto.Name,
        IsReserve = dto.IsReserve,
        Color = dto.Color,
        CoverageArea = [.. dto.CoverageArea],
        CoverageDistricts = [.. dto.CoverageDistricts],
        CoverageZipRanges = [.. dto.CoverageZipRanges]
    };
}

public sealed record DriverDto(
    Guid Id,
    Guid UserId,
    string Name,
    string? Phone,
    string? LicenseNumber,
    string? LicenseCategory,
    DateTime? LicenseExpiresOn,
    bool IsActive,
    bool IsOnDelivery,
    Guid? VehicleId = null,
    string? VehiclePlate = null,
    string? VehicleName = null,
    VehicleType? VehicleType = null);

/// <summary>Moves a driver to a vehicle (null: to none). Whoever drove that vehicle swaps places with them.</summary>
public sealed class AssignDriverRequest
{
    public Guid DriverId { get; set; }
    public Guid? VehicleId { get; set; }
}

public sealed class CreateDeliveryRequest
{
    public Guid? DriverId { get; set; }
    public Guid? VehicleId { get; set; }
    public DateTime? ScheduledFor { get; set; }
    public List<Guid> OrderIds { get; set; } = [];
    public string? Notes { get; set; }
}

public sealed class CancelDeliveryRequest
{
    public string Reason { get; set; } = string.Empty;
}

public sealed class DeliveryQuery
{
    public DeliveryStatus? Status { get; set; }
    public Guid? DriverId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed record DeliveryListItemDto
{
    public Guid Id { get; init; }
    public string Number { get; init; } = string.Empty;
    public DeliveryStatus Status { get; init; }
    public string DriverName { get; init; } = string.Empty;
    public string VehiclePlate { get; init; } = string.Empty;
    public VehicleType VehicleType { get; init; }
    public string? VehicleName { get; init; }
    public DateTime ScheduledFor { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public int StopsTotal { get; init; }
    public int StopsDelivered { get; init; }
    public int StopsFailed { get; init; }
    public DateTime? LastPositionAt { get; init; }
}

public sealed record DeliveryDto
{
    public Guid Id { get; init; }
    public string Number { get; init; } = string.Empty;
    public DeliveryStatus Status { get; init; }
    public Guid DriverId { get; init; }
    public string DriverName { get; init; } = string.Empty;
    public string? DriverPhone { get; init; }
    public Guid VehicleId { get; init; }
    public string VehiclePlate { get; init; } = string.Empty;
    public VehicleType VehicleType { get; init; }
    public string? VehicleModel { get; init; }
    public string? VehicleName { get; init; }
    public string? VehicleColor { get; init; }

    /// <summary>The vehicle the run had before it was replaced (breakdown).</summary>
    public string? PreviousVehiclePlate { get; init; }

    public DateTime? VehicleChangedAt { get; init; }
    public string? VehicleChangeReason { get; init; }
    public DateTime ScheduledFor { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string? Notes { get; init; }
    public string? CancellationReason { get; init; }
    public VehiclePositionDto? LastPosition { get; init; }
    public IReadOnlyList<DeliveryStopDto> Stops { get; init; } = [];
}

public sealed record DeliveryStopDto
{
    public Guid Id { get; init; }
    public Guid OrderId { get; init; }
    public string OrderNumber { get; init; } = string.Empty;
    public int Sequence { get; init; }
    public DeliveryStopStatus Status { get; init; }
    public string CustomerName { get; init; } = string.Empty;
    public string? CustomerPhone { get; init; }
    public AddressDto Address { get; init; } = new();
    public decimal Total { get; init; }

    /// <summary>Amount the driver must collect (on-delivery orders not yet paid).</summary>
    public decimal AmountToCollect { get; init; }

    public PaymentTiming PaymentTiming { get; init; }
    public PaymentStatus PaymentStatus { get; init; }
    public PaymentMethod? PaymentMethod { get; init; }
    public string? OrderNotes { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string? RecipientName { get; init; }
    public string? Notes { get; init; }
    public string? FailureReason { get; init; }
}

public sealed record VehiclePositionDto(
    Guid DeliveryId,
    string DeliveryNumber,
    double Latitude,
    double Longitude,
    double? SpeedKmh,
    double? Heading,
    DateTime RecordedAt,
    string? DriverName,
    string? VehiclePlate,
    VehicleType VehicleType,
    string? VehicleName = null,
    string? VehicleModel = null);

public sealed record TrailPointDto(double Latitude, double Longitude, DateTime RecordedAt);

public sealed class RecordPositionRequest
{
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public double? AccuracyMeters { get; set; }
    public double? SpeedKmh { get; set; }
    public double? Heading { get; set; }
    public DateTime? RecordedAt { get; set; }
}

public sealed class CompleteStopRequest
{
    public string? RecipientName { get; set; }
    public string? Notes { get; set; }

    /// <summary>Filled when the driver collected the payment at the door.</summary>
    public PaymentMethod? CollectedMethod { get; set; }

    public decimal? CollectedAmount { get; set; }
}

public sealed class FailStopRequest
{
    public string Reason { get; set; } = string.Empty;
}

/// <summary>
/// A coverage area learned from the tracker history of a vehicle: the delivery stops of the period and the
/// outline around them. Nothing is saved; the area goes to the vehicle's editor (or a save) as any drawn area.
/// </summary>
/// <param name="DaysLoaded">Days of the period already read from the tracker (the suggestion uses only these).</param>
/// <param name="DaysPending">Days still to read: ask again after <paramref name="NextReadAt"/> (one day per read).</param>
/// <param name="Positions">Tracker readings found in the days read.</param>
/// <param name="Area">The outline (empty when there were not enough stops).</param>
public sealed record CoverageSuggestionDto(
    string TrackerId,
    DateTime From,
    DateTime To,
    int DaysLoaded,
    int DaysPending,
    DateTime? NextReadAt,
    int Positions,
    IReadOnlyList<CoverageStopDto> Stops,
    IReadOnlyList<GeoPointDto> Area);

/// <param name="Minutes">How long the vehicle stood there.</param>
public sealed record CoverageStopDto(double Latitude, double Longitude, DateTime ArrivedAt, int Minutes);
