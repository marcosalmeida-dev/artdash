using System.Globalization;
using System.Text.Json;
using ArtDash.Infrastructure.Options;
using Microsoft.Extensions.Caching.Memory;

namespace ArtDash.Infrastructure.Geocoding;

/// <summary>
/// OpenStreetMap Nominatim (https://nominatim.org/release-docs/latest/api/Search/). Brazilian addresses are
/// searched from the most to the least precise form, and a result only counts when it is in the address's
/// city and state and at least at district level — the old browser lookup took the first hit of a free-text
/// search and, failing that, the CEP alone, which put pins in the wrong neighbourhood or even the wrong city.
/// <list type="number">
/// <item>structured: street with number, city, state;</item>
/// <item>free text without the district (the district often makes Nominatim miss);</item>
/// <item>free text with the district;</item>
/// <item>structured, street only (pin somewhere along the street);</item>
/// <item>the street without its last word, keeping only a road with nearly the same name — the Correios and
/// OpenStreetMap often spell a name differently ("Arno Hoeschl" × "Arno Hoeschel") — then its number;</item>
/// <item>district and city (approximate pin);</item>
/// <item>the CEP (approximate pin).</item>
/// </list>
/// The public server allows one request per second and asks for an identifying User-Agent: calls are spaced
/// across the whole application and answers are cached.
/// </summary>
internal sealed class NominatimGeocoder(
    HttpClient http,
    IMemoryCache cache,
    IOptions<GeocodingOptions> options,
    TimeProvider clock,
    ILogger<NominatimGeocoder> logger) : IGeocoder
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static DateTime _lastRequestAt = DateTime.MinValue;

    private static readonly TimeSpan FoundLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan NotFoundLifetime = TimeSpan.FromHours(1);

    public async Task<GeocodeMatch?> GeocodeAsync(Address address, CancellationToken cancellationToken)
    {
        if (!options.Value.Enabled || string.IsNullOrWhiteSpace(address.City) || string.IsNullOrWhiteSpace(address.State))
        {
            return null;
        }

        var key = "geocode:" + string.Join('|', Address.NormalizeZipCode(address.ZipCode), TextMatch.Normalize(address.Street),
            TextMatch.Normalize(address.Number), TextMatch.Normalize(address.District), TextMatch.Normalize(address.City),
            TextMatch.Normalize(address.State));

        if (cache.TryGetValue(key, out GeocodeMatch? cached))
        {
            return cached;
        }

        GeocodeMatch? match;
        try
        {
            match = await SearchAsync(address, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !cancellationToken.IsCancellationRequested)
        {
            // Provider down or slow: not cached, the next call tries again.
            logger.LogWarning(ex, "Geocoding failed for an address in {City}/{State}", address.City, address.State);
            return null;
        }

        cache.Set(key, match, match is null ? NotFoundLifetime : FoundLifetime);
        return match;
    }

    private async Task<GeocodeMatch?> SearchAsync(Address address, CancellationToken cancellationToken)
    {
        var street = AddressText.ExpandStreet(address.Street);
        var number = AddressText.CleanNumber(address.Number);
        var state = AddressText.StateName(address.State) ?? address.State.Trim();
        var city = address.City.Trim();
        var district = address.District?.Trim();
        var zip = Address.NormalizeZipCode(address.ZipCode);

        if (street.Length > 0)
        {
            var withNumber = number is null ? street : $"{number} {street}";
            var attempts = new List<Dictionary<string, string>>
            {
                new() { ["street"] = withNumber, ["city"] = city, ["state"] = state, ["country"] = "Brasil" },
                new() { ["q"] = Join(street, number, city, state) }
            };

            if (!string.IsNullOrWhiteSpace(district))
            {
                attempts.Add(new() { ["q"] = Join(street, number, district, city, state) });
            }

            if (number is not null)
            {
                attempts.Add(new() { ["street"] = street, ["city"] = city, ["state"] = state, ["country"] = "Brasil" });
            }

            foreach (var query in attempts)
            {
                if (await QueryAsync(query, address, LocationAccuracy.Street, cancellationToken) is { } match)
                {
                    return match;
                }
            }

            if (await SimilarStreetAsync(address, street, number, city, state, cancellationToken) is { } similar)
            {
                return similar;
            }
        }

        if (!string.IsNullOrWhiteSpace(district) &&
            await QueryAsync(new() { ["q"] = Join(district, city, state) }, address, LocationAccuracy.District, cancellationToken) is { } byDistrict)
        {
            return byDistrict with { Accuracy = LocationAccuracy.District };
        }

        if (zip.Length == 8 &&
            await QueryAsync(new() { ["postalcode"] = $"{zip[..5]}-{zip[5..]}", ["country"] = "Brasil" }, address, LocationAccuracy.District, cancellationToken) is { } byZip)
        {
            return byZip with { Accuracy = LocationAccuracy.District };
        }

        return null;
    }

    /// <summary>
    /// The street spelled differently in OpenStreetMap: searched without its last word (where a misspelling
    /// usually is), a road counts only when its name is nearly the same as the address's (or close and on the
    /// same CEP). With a number, the house is then searched under the road's OpenStreetMap name.
    /// </summary>
    private async Task<GeocodeMatch?> SimilarStreetAsync(
        Address address, string street, string? number, string city, string state, CancellationToken cancellationToken)
    {
        if (AddressText.WithoutLastWord(street) is not { } partial)
        {
            return null;
        }

        using var document = await FetchAsync(new() { ["q"] = Join(partial, city, state) }, cancellationToken);
        if (document is null || NominatimResults.PickSimilarStreet(document.RootElement, address, street) is not { } similar)
        {
            return null;
        }

        if (number is not null &&
            await QueryAsync(new() { ["street"] = $"{number} {similar.Road}", ["city"] = city, ["state"] = state, ["country"] = "Brasil" },
                address, LocationAccuracy.Exact, cancellationToken) is { } house)
        {
            return house;
        }

        return similar.Match;
    }

    /// <summary>One search; the first result in the right city and at least <paramref name="worst"/> precise.</summary>
    private async Task<GeocodeMatch?> QueryAsync(Dictionary<string, string> query, Address address, LocationAccuracy worst, CancellationToken cancellationToken)
    {
        using var document = await FetchAsync(query, cancellationToken);
        return document is null ? null : NominatimResults.Pick(document.RootElement, address, worst);
    }

    /// <summary>One search request; null when the provider answers with an error.</summary>
    private async Task<JsonDocument?> FetchAsync(Dictionary<string, string> query, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        query["format"] = "jsonv2";
        query["addressdetails"] = "1";
        query["limit"] = "5";
        query["countrycodes"] = "br";
        query["accept-language"] = "pt-BR";
        if (!string.IsNullOrWhiteSpace(settings.ContactEmail))
        {
            query["email"] = settings.ContactEmail.Trim();
        }

        var url = "search?" + string.Join('&', query.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}"));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("User-Agent", settings.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");

        await WaitTurnAsync(settings.MinIntervalMilliseconds, cancellationToken);

        using var response = await http.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            logger.LogWarning("Nominatim answered {Status}", (int)response.StatusCode);
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    /// <summary>Keeps every request of the application at least the minimum interval apart.</summary>
    private async Task WaitTurnAsync(int minIntervalMilliseconds, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var interval = TimeSpan.FromMilliseconds(Math.Max(1000, minIntervalMilliseconds));
            var wait = _lastRequestAt + interval - clock.GetUtcNow().UtcDateTime;
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, clock, cancellationToken);
            }

            _lastRequestAt = clock.GetUtcNow().UtcDateTime;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Join(params string?[] parts) =>
        string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
}

/// <summary>Reads Nominatim answers (jsonv2 with addressdetails) and decides whether a result can be trusted.</summary>
internal static class NominatimResults
{
    private static readonly string[] CityFields = ["city", "town", "village", "municipality", "city_district", "county"];

    public static GeocodeMatch? Pick(JsonElement results, Address address, LocationAccuracy worst)
    {
        if (results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (var item in results.EnumerateArray())
        {
            if (Evaluate(item, address) is { } match && match.Accuracy <= worst)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// The first road in the right city whose name is nearly the address's street (see
    /// <see cref="AddressText.SimilarStreet"/>), with the road's name as OpenStreetMap writes it.
    /// </summary>
    public static (GeocodeMatch Match, string Road)? PickSimilarStreet(JsonElement results, Address address, string street)
    {
        if (results.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var zip = Address.NormalizeZipCode(address.ZipCode);
        foreach (var item in results.EnumerateArray())
        {
            if (Evaluate(item, address) is not { Accuracy: <= LocationAccuracy.Street } match ||
                !item.TryGetProperty("address", out var details) ||
                Text(details, "road") is not { } road)
            {
                continue;
            }

            var sameZip = zip.Length == 8 && Address.NormalizeZipCode(Text(details, "postcode")) == zip;
            if (AddressText.SimilarStreet(road, street, sameZip))
            {
                return (match, road);
            }
        }

        return null;
    }

    private static string? Text(JsonElement details, string property) =>
        details.ValueKind == JsonValueKind.Object && details.TryGetProperty(property, out var value) &&
        value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    /// <summary>The result as a match, or null when it is in another city/state or coarser than a district.</summary>
    public static GeocodeMatch? Evaluate(JsonElement item, Address address)
    {
        if (!TryDouble(item, "lat", out var latitude) || !TryDouble(item, "lon", out var longitude))
        {
            return null;
        }

        var point = new GeoPoint(latitude, longitude);
        if (!point.IsValid)
        {
            return null;
        }

        if (!item.TryGetProperty("address", out var details) || details.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        // Same state (ISO 3166-2: "BR-SP"), when the result says.
        if (details.TryGetProperty("ISO3166-2-lvl4", out var iso) && iso.GetString() is { Length: > 3 } code &&
            !string.Equals(code[3..], address.State.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Same city: the most common way a free-text search goes wrong.
        var inCity = CityFields.Any(field =>
            details.TryGetProperty(field, out var value) && TextMatch.SameName(value.GetString(), address.City));
        if (!inCity)
        {
            return null;
        }

        var rank = item.TryGetProperty("place_rank", out var rankElement) && rankElement.TryGetInt32(out var r) ? r : 0;
        var hasNumber = details.TryGetProperty("house_number", out var houseNumber) && !string.IsNullOrWhiteSpace(houseNumber.GetString());

        LocationAccuracy? accuracy = rank switch
        {
            >= 30 when hasNumber => LocationAccuracy.Exact,
            >= 26 => LocationAccuracy.Street,
            >= 17 => LocationAccuracy.District,
            _ => null
        };

        return accuracy is null
            ? null
            : new GeocodeMatch(point, accuracy.Value, item.TryGetProperty("display_name", out var name) ? name.GetString() : null);
    }

    private static bool TryDouble(JsonElement item, string property, out double value)
    {
        value = 0;
        return item.TryGetProperty(property, out var element) &&
               (element.ValueKind == JsonValueKind.Number
                   ? element.TryGetDouble(out value)
                   : double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value));
    }
}

/// <summary>Brazilian address text as OpenStreetMap writes it.</summary>
internal static class AddressText
{
    private static readonly (string Abbreviation, string Full)[] StreetTypes =
    [
        ("r", "Rua"), ("av", "Avenida"), ("al", "Alameda"), ("trav", "Travessa"), ("tv", "Travessa"),
        ("pc", "Praça"), ("pca", "Praça"), ("pç", "Praça"), ("pça", "Praça"), ("rod", "Rodovia"),
        ("estr", "Estrada"), ("est", "Estrada"), ("lgo", "Largo"), ("lg", "Largo"), ("vl", "Vila"), ("bc", "Beco")
    ];

    private static readonly Dictionary<string, string> States = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AC"] = "Acre", ["AL"] = "Alagoas", ["AP"] = "Amapá", ["AM"] = "Amazonas", ["BA"] = "Bahia",
        ["CE"] = "Ceará", ["DF"] = "Distrito Federal", ["ES"] = "Espírito Santo", ["GO"] = "Goiás",
        ["MA"] = "Maranhão", ["MT"] = "Mato Grosso", ["MS"] = "Mato Grosso do Sul", ["MG"] = "Minas Gerais",
        ["PA"] = "Pará", ["PB"] = "Paraíba", ["PR"] = "Paraná", ["PE"] = "Pernambuco", ["PI"] = "Piauí",
        ["RJ"] = "Rio de Janeiro", ["RN"] = "Rio Grande do Norte", ["RS"] = "Rio Grande do Sul",
        ["RO"] = "Rondônia", ["RR"] = "Roraima", ["SC"] = "Santa Catarina", ["SP"] = "São Paulo",
        ["SE"] = "Sergipe", ["TO"] = "Tocantins"
    };

    public static string? StateName(string? uf) => uf is not null && States.TryGetValue(uf.Trim(), out var name) ? name : null;

    /// <summary>"R. Augusta" becomes "Rua Augusta", "Av Paulista" becomes "Avenida Paulista".</summary>
    public static string ExpandStreet(string? street)
    {
        var text = string.Join(' ', (street ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (text.Length == 0)
        {
            return text;
        }

        var space = text.IndexOf(' ');
        if (space <= 0)
        {
            return text;
        }

        var first = text[..space].TrimEnd('.', ':').ToLowerInvariant();
        foreach (var (abbreviation, full) in StreetTypes)
        {
            if (first == abbreviation)
            {
                return $"{full} {text[(space + 1)..]}";
            }
        }

        return text;
    }

    /// <summary>
    /// "Rua Desembargador Arno Hoeschl" becomes "Rua Desembargador Arno": null when too little would be left to
    /// search (the street type and one short word).
    /// </summary>
    public static string? WithoutLastWord(string street)
    {
        var words = street.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length >= 4 || (words.Length == 3 && words[1].Length > 3)
            ? string.Join(' ', words[..^1])
            : null;
    }

    /// <summary>
    /// Whether two street names are the same street spelled a little differently: at most one edit in eight
    /// characters, ignoring accents and case ("Hoeschl" × "Hoeschel"), or one in four on the same CEP.
    /// </summary>
    public static bool SimilarStreet(string? found, string? typed, bool sameZipCode)
    {
        var a = TextMatch.Normalize(found);
        var b = TextMatch.Normalize(typed);
        if (a.Length == 0 || b.Length == 0)
        {
            return false;
        }

        if (a == b)
        {
            return true;
        }

        var similarity = 1 - (double)EditDistance(a, b) / Math.Max(a.Length, b.Length);
        return similarity >= (sameZipCode ? 0.75 : 0.875);
    }

    private static int EditDistance(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    /// <summary>"S/N", "SN", "0" and empty mean no number.</summary>
    public static string? CleanNumber(string? number)
    {
        var text = (number ?? string.Empty).Trim();
        var compact = text.Replace("/", string.Empty, StringComparison.Ordinal).Replace(".", string.Empty, StringComparison.Ordinal);
        return text.Length == 0 || compact.Equals("sn", StringComparison.OrdinalIgnoreCase) || compact == "0" ? null : text;
    }
}
