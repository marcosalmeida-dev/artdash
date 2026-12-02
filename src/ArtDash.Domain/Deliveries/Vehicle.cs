namespace ArtDash.Domain.Deliveries;

/// <summary>
/// A car, motorcycle, van or truck used for deliveries. Besides the registration data it carries its route:
/// the coverage area (a polygon drawn on the map, a list of districts/cities and CEP ranges, any mix of the
/// three) that decides which orders it gets, and the driver currently at the wheel.
/// </summary>
public sealed class Vehicle : BaseSoftDeleteTenantEntity
{
    public const int MaxAreaPoints = 300;
    public const int MaxCoverageEntries = 200;
    public const int MaxCoverageEntryLength = 100;

    public string Plate { get; set; } = string.Empty;
    public VehicleType Type { get; set; } = VehicleType.Car;

    /// <summary>Optional name shown with the plate ("Caminhão 03", "Zona Sul").</summary>
    public string? Name { get; set; }

    public string? Model { get; set; }
    public decimal? CapacityKg { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Notes { get; set; }

    /// <summary>
    /// Vehicle id in the tracker (BMS). Optional: when empty the vehicle is linked to the tracker
    /// vehicle with the same plate.
    /// </summary>
    public string? TrackerId { get; set; }

    /// <summary>
    /// A spare vehicle: it never receives orders automatically and is offered first when another one breaks
    /// down. It may still have a coverage area (used to rank it as a substitute).
    /// </summary>
    public bool IsReserve { get; set; }

    /// <summary>Colour of the route on the maps (#RRGGBB). Null: the map picks one from the plate.</summary>
    public string? Color { get; set; }

    /// <summary>The driver at the wheel now. A driver drives one vehicle at a time.</summary>
    public Guid? DriverId { get; private set; }

    public Driver? Driver { get; private set; }

    /// <summary>Set while the vehicle is broken or in maintenance: no new runs, no automatic orders.</summary>
    public DateTime? OutOfServiceSince { get; private set; }

    public string? OutOfServiceReason { get; private set; }

    /// <summary>Coverage polygon (empty, or at least 3 vertices).</summary>
    public List<GeoPoint> CoverageArea { get; private set; } = [];

    /// <summary>District or city names covered (compared without accents or case).</summary>
    public List<string> CoverageDistricts { get; private set; } = [];

    /// <summary>CEP ranges covered, stored as "00000000-99999999" (see <see cref="ZipRange"/>).</summary>
    public List<string> CoverageZipRanges { get; private set; } = [];

    public bool IsInService => IsActive && OutOfServiceSince is null;

    public bool HasCoverage => CoverageArea.Count >= 3 || CoverageDistricts.Count > 0 || CoverageZipRanges.Count > 0;

    /// <summary>"abc-1d23" becomes "ABC1D23" (old and Mercosul formats).</summary>
    public static string NormalizePlate(string plate) =>
        new((plate ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>
    /// Whether a tracker vehicle is this one: by the explicit tracker id when set, otherwise by plate.
    /// </summary>
    public bool IsTrackedAs(string trackerId, string? trackerPlate) =>
        string.IsNullOrWhiteSpace(TrackerId)
            ? !string.IsNullOrWhiteSpace(trackerPlate) && NormalizePlate(trackerPlate) == Plate
            : string.Equals(TrackerId.Trim(), trackerId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Replaces the coverage. Every part is optional; invalid entries are rejected with a message.</summary>
    public void SetCoverage(IEnumerable<GeoPoint>? area, IEnumerable<string>? districts, IEnumerable<string>? zipRanges)
    {
        var points = (area ?? []).ToList();
        if (points.Count is > 0 and < 3)
        {
            throw new DomainException("A área de cobertura precisa de pelo menos 3 pontos no mapa.");
        }

        if (points.Count > MaxAreaPoints)
        {
            throw new DomainException($"A área de cobertura pode ter no máximo {MaxAreaPoints} pontos.");
        }

        if (points.Any(p => !p.IsValid))
        {
            throw new DomainException("A área de cobertura tem coordenadas inválidas.");
        }

        var names = new List<string>();
        foreach (var raw in districts ?? [])
        {
            var name = string.Join(' ', (raw ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (name.Length == 0 || names.Any(n => TextMatch.SameName(n, name)))
            {
                continue;
            }

            if (name.Length > MaxCoverageEntryLength)
            {
                throw new DomainException($"Nome de bairro/cidade muito longo: \"{name[..30]}...\".");
            }

            names.Add(name);
        }

        var ranges = new List<string>();
        foreach (var raw in zipRanges ?? [])
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            if (!ZipRange.TryParse(raw, out var range))
            {
                throw new DomainException($"Faixa de CEP inválida: \"{raw.Trim()}\". Use um prefixo (ex.: 045) ou \"04000-000 a 04999-999\".");
            }

            var stored = range.ToString();
            if (!ranges.Contains(stored))
            {
                ranges.Add(stored);
            }
        }

        if (names.Count > MaxCoverageEntries || ranges.Count > MaxCoverageEntries)
        {
            throw new DomainException($"Informe no máximo {MaxCoverageEntries} bairros/cidades e {MaxCoverageEntries} faixas de CEP.");
        }

        CoverageArea = points.Select(p => new GeoPoint(Math.Round(p.Latitude, 6), Math.Round(p.Longitude, 6))).ToList();
        CoverageDistricts = names;
        CoverageZipRanges = ranges;
    }

    public IReadOnlyList<ZipRange> ParsedZipRanges() =>
        CoverageZipRanges.Select(r => ZipRange.TryParse(r, out var range) ? range : (ZipRange?)null)
            .Where(r => r is not null)
            .Select(r => r!.Value)
            .ToList();

    /// <summary>Links the driver at the wheel (null: nobody). Uniqueness across vehicles is the caller's job.</summary>
    public void AssignDriver(Driver? driver)
    {
        if (driver is { IsActive: false })
        {
            throw new DomainException($"O motorista {driver.Name} está inativo.");
        }

        DriverId = driver?.Id;
        Driver = driver;
    }

    public void MarkOutOfService(string reason, DateTime now)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new DomainException("Informe o motivo (quebra, manutenção...).");
        }

        OutOfServiceReason = reason.Trim();
        OutOfServiceSince ??= now;
    }

    public void ReturnToService()
    {
        OutOfServiceSince = null;
        OutOfServiceReason = null;
    }

    public void EnsureInService()
    {
        if (!IsActive)
        {
            throw new DomainException($"O veículo {Plate} está inativo.");
        }

        if (OutOfServiceSince is not null)
        {
            throw new DomainException($"O veículo {Plate} está fora de serviço ({OutOfServiceReason}).");
        }
    }
}

/// <summary>
/// A CEP range of a coverage area. Accepts a prefix ("045" covers 04500-000 to 04599-999), one CEP or two
/// CEPs ("04000-000 a 04999-999", "04000000-04999999").
/// </summary>
public readonly record struct ZipRange(string From, string To)
{
    public bool Contains(string? zipCode)
    {
        var digits = Address.NormalizeZipCode(zipCode);
        return digits.Length == 8 &&
               string.CompareOrdinal(digits, From) >= 0 &&
               string.CompareOrdinal(digits, To) <= 0;
    }

    /// <summary>The stored form: "04000000-04999999".</summary>
    public override string ToString() => $"{From}-{To}";

    /// <summary>"04000-000 a 04999-999".</summary>
    public string ToDisplay() => From == To ? Format(From) : $"{Format(From)} a {Format(To)}";

    public static bool TryParse(string? text, out ZipRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var ceps = System.Text.RegularExpressions.Regex.Matches(text, @"(?<!\d)\d{5}-?\d{3}(?!\d)")
            .Select(m => m.Value.Replace("-", string.Empty, StringComparison.Ordinal))
            .ToList();

        if (ceps.Count is 1 or 2)
        {
            var from = ceps[0];
            var to = ceps[^1];
            if (string.CompareOrdinal(from, to) > 0)
            {
                (from, to) = (to, from);
            }

            range = new ZipRange(from, to);
            return true;
        }

        var prefix = text.Trim();
        if (ceps.Count == 0 && prefix.Length is >= 1 and <= 8 && prefix.All(char.IsAsciiDigit))
        {
            range = new ZipRange(prefix.PadRight(8, '0'), prefix.PadRight(8, '9'));
            return true;
        }

        return false;
    }

    private static string Format(string digits) => $"{digits[..5]}-{digits[5..]}";
}

/// <summary>
/// The driver profile of a user with the Driver role: license data used by the back office.
/// </summary>
public sealed class Driver : BaseSoftDeleteTenantEntity
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Phone { get; set; }

    /// <summary>CNH number.</summary>
    public string? LicenseNumber { get; set; }

    /// <summary>CNH category (A, B, C, D, E, AB...).</summary>
    public string? LicenseCategory { get; set; }

    public DateOnly? LicenseExpiresOn { get; set; }
    public bool IsActive { get; set; } = true;
}
