using ArtDash.Shared.Contracts.Deliveries;
using ArtDash.UI.Client.Components.Maps;

namespace ArtDash.UI.Client.Services;

/// <summary>
/// How vehicles and their routes are named on every screen: "Carlos Silva · Caminhão 03 · ABC-1D23" (driver,
/// then the vehicle's name — or its type and model — then the plate).
/// </summary>
public static class FleetText
{
    /// <summary>"ABC1D23" is shown as "ABC-1D23" (old and Mercosul plates).</summary>
    public static string Plate(string? plate)
    {
        if (string.IsNullOrWhiteSpace(plate))
        {
            return string.Empty;
        }

        var normalized = new string(plate.Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return normalized.Length == 7 ? $"{normalized[..3]}-{normalized[3..]}" : plate.Trim();
    }

    /// <summary>The vehicle's name, or its type and model: "Caminhão 03", "Caminhão VW Delivery 9.170".</summary>
    public static string Kind(IStringLocalizer localizer, VehicleType? type, string? name, string? model)
    {
        if (!string.IsNullOrWhiteSpace(name))
        {
            return name.Trim();
        }

        var typeName = type is { } t ? localizer.Enum(t) : string.Empty;
        return string.Join(' ', new[] { typeName, model?.Trim() }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }

    /// <summary>"Caminhão 03 · ABC-1D23".</summary>
    public static string Vehicle(IStringLocalizer localizer, VehicleType? type, string? name, string? model, string? plate) =>
        Join(Kind(localizer, type, name, model), Plate(plate));

    /// <summary>"Carlos Silva · Caminhão 03 · ABC-1D23" (the driver is left out when unknown).</summary>
    public static string DriverAndVehicle(IStringLocalizer localizer, string? driverName, VehicleType? type, string? name, string? model, string? plate) =>
        Join(driverName?.Trim(), Kind(localizer, type, name, model), Plate(plate));

    public static string Vehicle(IStringLocalizer localizer, VehicleDto vehicle) =>
        Vehicle(localizer, vehicle.Type, vehicle.Name, vehicle.Model, vehicle.Plate);

    /// <summary>A short tag for a marker: the driver's first name and the plate ("Carlos · ABC-1D23").</summary>
    public static string MarkerTag(string? driverName, string? plate)
    {
        var first = driverName?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return Join(first, Plate(plate));
    }

    /// <summary>"0,8 km" / "12 km"; "—" when unknown.</summary>
    public static string Distance(double? km) => km switch
    {
        null => "—",
        < 0.05 => "0 km",
        < 10 => $"{km.Value.ToString("0.0", Fmt.Culture)} km",
        _ => $"{Math.Round(km.Value).ToString("0", Fmt.Culture)} km"
    };

    /// <summary>Why an order fits a route, short: "dentro da área", "bairro Moema", "a 1,2 km da área".</summary>
    public static string Match(IStringLocalizer localizer, RouteMatch match, double? km) => match switch
    {
        RouteMatch.InsideArea => localizer["Routing.Match.InsideArea"],
        RouteMatch.District => localizer["Routing.Match.District"],
        RouteMatch.ZipRange => localizer["Routing.Match.ZipRange"],
        RouteMatch.NearArea => localizer["Routing.Match.NearArea", Distance(km)],
        RouteMatch.NearRoute => localizer["Routing.Match.NearRoute", Distance(km)],
        _ => localizer["Routing.Match.None"]
    };

    /// <summary>A colour for a vehicle without one (same palette and hash as js/map.js).</summary>
    public static string Color(string? color, Guid key)
    {
        if (!string.IsNullOrWhiteSpace(color))
        {
            return color;
        }

        string[] palette = ["#2F6FED", "#E8590C", "#2B8A3E", "#7048E8", "#C2255C", "#0C8599", "#E67700", "#5C940D"];
        var hash = 0;
        foreach (var c in key.ToString())
        {
            hash = unchecked((hash << 5) - hash + c);
        }

        return palette[Math.Abs(hash % palette.Length)];
    }

    /// <summary>Colours offered for a route.</summary>
    public static readonly IReadOnlyList<string> Palette =
        ["#2F6FED", "#E8590C", "#2B8A3E", "#7048E8", "#C2255C", "#0C8599", "#E67700", "#5C940D", "#495057"];

    public static MapArea? Area(VehicleDto vehicle, IStringLocalizer localizer, bool highlight = false) =>
        vehicle.CoverageArea.Count < 3
            ? null
            : new MapArea(
                vehicle.Id.ToString(),
                vehicle.CoverageArea.Select(p => new MapPoint(p.Latitude, p.Longitude)).ToList(),
                Color(vehicle.Color, vehicle.Id),
                Vehicle(localizer, vehicle),
                highlight);

    private static string Join(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
}
