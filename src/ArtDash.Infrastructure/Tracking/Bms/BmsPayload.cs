using System.Globalization;
using System.Text;
using System.Text.Json;

namespace ArtDash.Infrastructure.Tracking.Bms;

/// <summary>
/// Reads the BMS models (Veículo, Dispositivo, Posição — see "API de Integração BMS Rastreamento" v1.8).
/// The document lists the field names but not their types, so the reader is deliberately tolerant: names
/// are matched case-insensitively, numbers may come as strings, dates as Unix time (s or ms) or as text,
/// and nested values (driver, event) as a string or an object with a name.
/// </summary>
internal static class BmsPayload
{
    private static readonly string[] IgnitionComponentNames = ["ignicao", "ultimo status ignicao"];

    private static readonly string[] LocalDateFormats =
    [
        "dd/MM/yyyy HH:mm:ss",
        "dd/MM/yyyy HH:mm",
        "dd/MM/yyyy HH:mm:ss.fff",
        "dd/MM/yyyy"
    ];

    /// <summary>The "object" of the vehicle services (lista, última posição, dados novos): an array of Veículo.</summary>
    public static IReadOnlyList<TrackerVehicleReading> ReadVehicles(JsonElement payload, TimeZoneInfo zone)
    {
        var vehicles = new List<TrackerVehicleReading>();
        foreach (var item in Items(payload))
        {
            if (ReadVehicle(item, zone) is { } vehicle)
            {
                vehicles.Add(vehicle);
            }
        }

        return vehicles;
    }

    /// <summary>The "object" of the history service: a Veículo (or an array) whose devices carry the positions.</summary>
    public static IReadOnlyList<TrackerPositionReading> ReadPositions(JsonElement payload, TimeZoneInfo zone)
    {
        var positions = new List<TrackerPositionReading>();
        foreach (var item in Items(payload))
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            // Some services answer with bare positions instead of vehicles.
            if (TryGet(item, "latitude", out _))
            {
                if (ReadPosition(item, zone) is { } position)
                {
                    positions.Add(position);
                }

                continue;
            }

            positions.AddRange(PositionsOf(item, zone));
        }

        return positions;
    }

    /// <summary>The session token of a Handshake and when it expires (UTC), if the provider said so.</summary>
    public static (string? Token, DateTime? ExpiresAt) ReadHandshake(JsonElement payload, TimeZoneInfo zone) =>
        payload.ValueKind == JsonValueKind.Object
            ? (Text(payload, "token"), Date(payload, "expiration", zone))
            : (null, null);

    private static TrackerVehicleReading? ReadVehicle(JsonElement vehicle, TimeZoneInfo zone)
    {
        if (vehicle.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var id = Text(vehicle, "id") ?? Text(vehicle, "veiculoId");
        if (id is null)
        {
            return null;
        }

        // "descricao" is a free-text note (installer, install spot...), so brand and model come first.
        var description = JoinNonEmpty(" ", Text(vehicle, "marca"), Text(vehicle, "modelo")) ?? ShortNote(Text(vehicle, "descricao"));

        string? driver = null;
        if (TryGet(vehicle, "motoristas", out var drivers) && drivers.ValueKind == JsonValueKind.Array)
        {
            driver = drivers.EnumerateArray().Select(NameOf).FirstOrDefault(n => n is not null);
        }

        return new TrackerVehicleReading(
            id,
            Text(vehicle, "placa"),
            description,
            Name(vehicle, "frota"),
            driver,
            PositionsOf(vehicle, zone));
    }

    /// <summary>Positions of every device of the vehicle (main and backup trackers), plus any at vehicle level.</summary>
    private static List<TrackerPositionReading> PositionsOf(JsonElement vehicle, TimeZoneInfo zone)
    {
        var positions = new List<TrackerPositionReading>();

        if (TryGet(vehicle, "dispositivos", out var devices) && devices.ValueKind == JsonValueKind.Array)
        {
            foreach (var device in devices.EnumerateArray().Where(d => d.ValueKind == JsonValueKind.Object))
            {
                AddPositions(device, "posicoes", positions, zone);
                AddPosition(device, "ultimaPosicao", positions, zone);
            }
        }

        AddPositions(vehicle, "posicoes", positions, zone);
        AddPosition(vehicle, "ultimaPosicao", positions, zone);
        AddPosition(vehicle, "posicao", positions, zone);
        return positions;
    }

    private static void AddPositions(JsonElement owner, string name, List<TrackerPositionReading> target, TimeZoneInfo zone)
    {
        if (TryGet(owner, name, out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (ReadPosition(item, zone) is { } position)
                {
                    target.Add(position);
                }
            }
        }
    }

    private static void AddPosition(JsonElement owner, string name, List<TrackerPositionReading> target, TimeZoneInfo zone)
    {
        if (TryGet(owner, name, out var item) && ReadPosition(item, zone) is { } position)
        {
            target.Add(position);
        }
    }

    private static TrackerPositionReading? ReadPosition(JsonElement position, TimeZoneInfo zone)
    {
        if (position.ValueKind != JsonValueKind.Object ||
            Number(position, "latitude") is not { } latitude ||
            Number(position, "longitude") is not { } longitude)
        {
            return null;
        }

        // The GPS time is when the fix was taken; the others are when it travelled through the platform.
        var recordedAt = Date(position, "dataGPS", zone)
                         ?? Date(position, "dataEquipamento", zone)
                         ?? Date(position, "dataGateway", zone)
                         ?? Date(position, "dataProcessamento", zone);

        if (recordedAt is null)
        {
            return null;
        }

        var heading = Number(position, "proa");
        var speed = Number(position, "velocidade");
        var eventName = Name(position, "evento");

        return new TrackerPositionReading(
            latitude,
            longitude,
            speed is >= 0 ? speed : null,
            heading is >= 0 and <= 360 ? heading : null,
            recordedAt.Value,
            Ignition(position, eventName),
            Name(position, "endereco"),
            Name(position, "motorista"),
            eventName,
            Bool(position, "validade") ?? true);
    }

    /// <summary>
    /// Ignition state: an explicit field, the component named exactly "Ignição" (the BMS devices send a list
    /// of Componente: id, nome, valor — "Último Status Ignição" is the fallback; "Tempo Ignição Ligada" and
    /// similar are durations, not states) or, as a last resort, an event such as "Ignição desligada".
    /// Null when the device does not report it.
    /// </summary>
    private static bool? Ignition(JsonElement position, string? eventName)
    {
        if (Bool(position, "ignicao") is { } explicitValue)
        {
            return explicitValue;
        }

        if (TryGet(position, "componentes", out var components))
        {
            var states = new Dictionary<string, bool>(StringComparer.Ordinal);

            if (components.ValueKind == JsonValueKind.Array)
            {
                foreach (var component in components.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object))
                {
                    var name = Text(component, "nome") ?? Text(component, "descricao");
                    if (name is not null && TryGet(component, "valor", out var value) && BoolOf(value) is { } state)
                    {
                        states.TryAdd(Fold(name).Trim(), state);
                    }
                }
            }
            else if (components.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in components.EnumerateObject())
                {
                    var value = property.Value.ValueKind == JsonValueKind.Object && TryGet(property.Value, "valor", out var inner)
                        ? inner
                        : property.Value;

                    if (BoolOf(value) is { } state)
                    {
                        states.TryAdd(Fold(property.Name).Trim(), state);
                    }
                }
            }

            foreach (var name in IgnitionComponentNames)
            {
                if (states.TryGetValue(name, out var state))
                {
                    return state;
                }
            }
        }

        if (eventName is not null)
        {
            var folded = Fold(eventName);
            if (folded.Contains("ignic", StringComparison.Ordinal))
            {
                if (folded.Contains("deslig", StringComparison.Ordinal))
                {
                    return false;
                }

                if (folded.Contains("lig", StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return null;
    }

    // ------------------------------------------------------------ primitives

    private static IEnumerable<JsonElement> Items(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.EnumerateArray(),
        JsonValueKind.Object => [element],
        _ => []
    };

    private static bool TryGet(JsonElement owner, string name, out JsonElement value)
    {
        if (owner.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in owner.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined);
                }
            }
        }

        value = default;
        return false;
    }

    private static string? Text(JsonElement owner, string name) =>
        TryGet(owner, name, out var value) ? TextOf(value) : null;

    private static string? TextOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() is { } text && !string.IsNullOrWhiteSpace(text) && text != "null" ? text.Trim() : null,
        JsonValueKind.Number => value.GetRawText(),
        _ => null
    };

    /// <summary>A string, or the name/description of an object (motorista, evento, frota, endereço).</summary>
    private static string? Name(JsonElement owner, string name) =>
        TryGet(owner, name, out var value) ? NameOf(value) : null;

    private static string? NameOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => TextOf(value),
        JsonValueKind.Object => Text(value, "nome") ?? Text(value, "descricao") ?? Text(value, "name") ?? Text(value, "endereco"),
        _ => null
    };

    private static double? Number(JsonElement owner, string name)
    {
        if (!TryGet(owner, name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            return double.IsFinite(number) ? number : null;
        }

        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString()?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return double.IsFinite(parsed) ? parsed : null;
        }

        return null;
    }

    private static bool? Bool(JsonElement owner, string name) =>
        TryGet(owner, name, out var value) ? BoolOf(value) : null;

    private static bool? BoolOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Number => value.TryGetDouble(out var number) ? number != 0 : null,
        JsonValueKind.String => Fold(value.GetString() ?? string.Empty).Trim() switch
        {
            "1" or "true" or "sim" or "s" or "on" or "ligada" or "ligado" => true,
            "0" or "false" or "nao" or "n" or "off" or "desligada" or "desligado" => false,
            _ => null
        },
        _ => null
    };

    private static DateTime? Date(JsonElement owner, string name, TimeZoneInfo zone)
    {
        if (!TryGet(owner, name, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var epoch))
        {
            return FromEpoch(epoch);
        }

        if (value.ValueKind != JsonValueKind.String || value.GetString()?.Trim() is not { Length: > 0 } text)
        {
            return null;
        }

        if (text.All(char.IsAsciiDigit) && double.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var digits))
        {
            return FromEpoch(digits);
        }

        // Brazilian day-first dates first: the invariant parser would read 06/09 as June 9th.
        if (text.Contains('/') &&
            DateTime.TryParseExact(text, LocalDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var local))
        {
            return FromProviderLocal(local, zone);
        }

        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out var parsed))
        {
            return parsed.Kind switch
            {
                DateTimeKind.Utc => parsed,
                DateTimeKind.Local => parsed.ToUniversalTime(),
                _ => FromProviderLocal(parsed, zone)
            };
        }

        return null;
    }

    /// <summary>Unix time in seconds or milliseconds (anything above 10^11 cannot be seconds before year 5000).</summary>
    private static DateTime? FromEpoch(double value)
    {
        if (value <= 0 || !double.IsFinite(value))
        {
            return null;
        }

        try
        {
            var milliseconds = value > 1e11 ? value : value * 1000;
            return DateTimeOffset.FromUnixTimeMilliseconds((long)milliseconds).UtcDateTime;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    private static DateTime FromProviderLocal(DateTime local, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        return zone.IsInvalidTime(unspecified)
            ? DateTime.SpecifyKind(unspecified - zone.BaseUtcOffset, DateTimeKind.Utc)
            : TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
    }

    /// <summary>Lower case without accents ("Ignição" → "ignicao").</summary>
    private static string Fold(string text)
    {
        var decomposed = text.Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    /// <summary>First line of a free-text note, shortened for a list.</summary>
    private static string? ShortNote(string? note)
    {
        var line = note?.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        return string.IsNullOrWhiteSpace(line) ? null : line.Length <= 60 ? line : line[..60].TrimEnd() + "…";
    }

    private static string? JoinNonEmpty(string separator, params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return present.Length == 0 ? null : string.Join(separator, present);
    }
}
