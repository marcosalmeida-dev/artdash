using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArtDash.Application.Common.Extensions;
using ArtDash.Infrastructure.Options;
using Microsoft.Extensions.Caching.Memory;

namespace ArtDash.Infrastructure.Tracking.Bms;

/// <summary>
/// BMS Rastreamento integration API (https://apiv1.1gps.com.br, document v1.8). Every service is a POST with
/// a JSON content type; the session token travels in the <c>token</c> header and every answer is wrapped in
/// <c>{ status, responseMessage, object }</c> (status OK, INVALIDO, EXPIRADO, ERRO or NAOPERMITIDO — and, not
/// in the document, VAZIO for "nothing new", which is a success).
/// The token of each tenant's credential is cached until it expires; an EXPIRADO/NAOPERMITIDO answer logs in
/// again once and retries.
/// <para>
/// Behaviour observed against the live API (not in the document): services without parameters must be sent
/// with an empty body — <c>posicoes/ultimaPosicao</c> answers 400 to <c>{}</c> — and the provider rejects
/// requests less than 2 seconds apart (INVALIDO), so calls of one credential are spaced.
/// </para>
/// </summary>
internal sealed class BmsVehicleTracker(
    HttpClient http,
    IMemoryCache cache,
    IOptions<TrackerOptions> options,
    TimeProvider clock,
    ILogger<BmsVehicleTracker> logger) : IVehicleTracker
{
    private const string LoginPath = "seguranca/logon";
    private const string VehiclesPath = "veiculos";
    private const string LastPositionPath = "posicoes/ultimaPosicao";
    private const string NewDataPath = "integracao/dados_novos";
    private const string HistoryPath = "posicoes/veiculo";

    private static readonly TimeSpan DefaultTokenLifetime = TimeSpan.FromHours(2);

    /// <summary>The provider refuses requests closer than 2 s (per credential); keep a margin.</summary>
    private static readonly TimeSpan MinSpacing = TimeSpan.FromMilliseconds(2500);

    /// <summary>Vehicle names, fleets and plates barely change; the last-position service does not carry the model.</summary>
    private static readonly TimeSpan MetadataLifetime = TimeSpan.FromMinutes(30);

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> LoginGates = new();
    private static readonly ConcurrentDictionary<string, RequestSpacer> Spacers = new();

    private TimeZoneInfo Zone => TenantClock.Resolve(options.Value.ProviderTimeZoneId);

    public async Task<IReadOnlyList<TrackerVehicleReading>> GetVehiclesAsync(TrackerCredentials credentials, CancellationToken cancellationToken) =>
        BmsPayload.ReadVehicles(await CallAsync(credentials, VehiclesPath, null, null, cancellationToken), Zone);

    public async Task<IReadOnlyList<TrackerVehicleReading>> GetLastPositionsAsync(TrackerCredentials credentials, CancellationToken cancellationToken)
    {
        var readings = BmsPayload.ReadVehicles(await CallAsync(credentials, LastPositionPath, null, null, cancellationToken), Zone);
        var metadata = await GetMetadataAsync(credentials, cancellationToken);
        if (metadata.Count == 0)
        {
            return readings;
        }

        // The position service leaves brand/model empty: take the name and fleet from the vehicle list.
        return readings
            .Select(r => metadata.TryGetValue(r.TrackerId, out var meta)
                ? r with
                {
                    Plate = r.Plate ?? meta.Plate,
                    Description = meta.Description ?? r.Description,
                    Fleet = r.Fleet ?? meta.Fleet,
                    DriverName = r.DriverName ?? meta.DriverName
                }
                : r)
            .ToList();
    }

    /// <summary>The vehicle list of the credential, cached for 30 minutes. A failure here never hides the positions.</summary>
    private async Task<IReadOnlyDictionary<string, TrackerVehicleReading>> GetMetadataAsync(TrackerCredentials credentials, CancellationToken cancellationToken)
    {
        var key = $"artdash:bms-vehicles:{TokenKey(credentials)}";
        if (cache.TryGetValue(key, out IReadOnlyDictionary<string, TrackerVehicleReading>? cached) && cached is not null)
        {
            return cached;
        }

        try
        {
            var vehicles = await GetVehiclesAsync(credentials, cancellationToken);
            var byId = vehicles
                .GroupBy(v => v.TrackerId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            cache.Set(key, (IReadOnlyDictionary<string, TrackerVehicleReading>)byId, MetadataLifetime);
            return byId;
        }
        catch (ExternalServiceException ex)
        {
            logger.LogWarning(ex, "BMS vehicle list could not be read; positions are shown without brand/model");
            return new Dictionary<string, TrackerVehicleReading>();
        }
    }

    public async Task<IReadOnlyList<TrackerVehicleReading>> GetNewPositionsAsync(TrackerCredentials credentials, CancellationToken cancellationToken) =>
        BmsPayload.ReadVehicles(await CallAsync(credentials, NewDataPath, null, null, cancellationToken), Zone);

    public async Task<IReadOnlyList<TrackerPositionReading>> GetHistoryAsync(
        TrackerCredentials credentials,
        string trackerVehicleId,
        DateTime fromUtc,
        DateTime toUtc,
        CancellationToken cancellationToken)
    {
        // The document says 30 days per call, but the live API refuses more than one ("É permitido somente 1 dia de relatório").
        if (toUtc - fromUtc > TimeSpan.FromDays(1))
        {
            fromUtc = toUtc.AddDays(-1);
        }

        var headers = new Dictionary<string, string>
        {
            ["dataInicial"] = Timestamp(fromUtc),
            ["dataFinal"] = Timestamp(toUtc)
        };

        var body = new Dictionary<string, object?> { ["id"] = NumberOrText(trackerVehicleId) };
        var payload = await CallAsync(credentials, HistoryPath, body, headers, cancellationToken);
        return BmsPayload.ReadPositions(payload, Zone);
    }

    // ------------------------------------------------------------ transport

    private async Task<JsonElement> CallAsync(
        TrackerCredentials credentials,
        string path,
        object? body,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var token = await GetTokenAsync(credentials, renew: attempt > 1, cancellationToken);

            using var request = CreateRequest(path, body);
            request.Headers.TryAddWithoutValidation("token", token);
            foreach (var (name, value) in headers ?? new Dictionary<string, string>())
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }

            var answer = await SendAsync(request, path, TokenKey(credentials), cancellationToken);
            if (answer.Status == BmsStatus.Ok)
            {
                return answer.Payload;
            }

            // An expired or revoked session: log in again once.
            if (attempt == 1 && answer.Status is BmsStatus.Expired or BmsStatus.NotAllowed)
            {
                cache.Remove(TokenKey(credentials));
                continue;
            }

            throw new ExternalServiceException(Describe(answer));
        }
    }

    private async Task<string> GetTokenAsync(TrackerCredentials credentials, bool renew, CancellationToken cancellationToken)
    {
        var key = TokenKey(credentials);
        if (!renew && cache.TryGetValue(key, out string? cached) && cached is not null)
        {
            return cached;
        }

        var gate = LoginGates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            // Another caller may have logged in while this one waited.
            if (!renew && cache.TryGetValue(key, out cached) && cached is not null)
            {
                return cached;
            }

            var handshake = new Dictionary<string, object?>
            {
                ["username"] = credentials.Username,
                ["password"] = credentials.Password,
                ["appid"] = NumberOrText(credentials.AppId)
            };

            using var request = CreateRequest(LoginPath, handshake);
            var answer = await SendAsync(request, LoginPath, key, cancellationToken);
            if (answer.Status != BmsStatus.Ok)
            {
                throw new ExternalServiceException(answer.Status == BmsStatus.Invalid || answer.Status == BmsStatus.NotAllowed
                    ? $"O rastreador (BMS) recusou o login: {answer.Message ?? "usuário, senha ou App ID inválidos"}."
                    : Describe(answer));
            }

            var (token, expiresAt) = BmsPayload.ReadHandshake(answer.Payload, Zone);
            if (string.IsNullOrWhiteSpace(token))
            {
                throw new ExternalServiceException("O rastreador (BMS) aceitou o login mas não devolveu o token de acesso.");
            }

            var lifetime = expiresAt is { } at ? at - clock.GetUtcNow().UtcDateTime - TimeSpan.FromMinutes(2) : DefaultTokenLifetime;
            if (lifetime < TimeSpan.FromMinutes(1))
            {
                lifetime = TimeSpan.FromMinutes(1);
            }

            cache.Set(key, token, lifetime > TimeSpan.FromHours(12) ? TimeSpan.FromHours(12) : lifetime);
            return token;
        }
        finally
        {
            gate.Release();
        }
    }

    private static HttpRequestMessage CreateRequest(string path, object? body)
    {
        // The API refuses requests without the JSON content type, even for services with no body. Those must
        // carry an empty body: "{}" makes posicoes/ultimaPosicao answer 400.
        HttpContent content = body is null
            ? new ByteArrayContent([])
            : new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8);

        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
        return new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
    }

    /// <summary>Reserves the next slot of the credential, at least <see cref="MinSpacing"/> after the previous one.</summary>
    private async Task WaitForSlotAsync(string key, CancellationToken cancellationToken)
    {
        var spacer = Spacers.GetOrAdd(key, _ => new RequestSpacer());
        TimeSpan wait;

        lock (spacer)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var slot = spacer.NextSlot > now ? spacer.NextSlot : now;
            spacer.NextSlot = slot + MinSpacing;
            wait = slot - now;
        }

        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, clock, cancellationToken);
        }
    }

    private sealed class RequestSpacer
    {
        public DateTime NextSlot { get; set; } = DateTime.MinValue;
    }

    private async Task<BmsAnswer> SendAsync(HttpRequestMessage request, string path, string spacingKey, CancellationToken cancellationToken)
    {
        await WaitForSlotAsync(spacingKey, cancellationToken);

        string content;
        HttpStatusCode statusCode;

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            statusCode = response.StatusCode;
            content = await response.Content.ReadAsStringAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning(ex, "BMS {Path} could not be reached", path);
            throw new ExternalServiceException("Não foi possível comunicar com o rastreador (BMS). Tente novamente em instantes.", ex);
        }

        JsonDocument? document = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(content))
            {
                try
                {
                    document = JsonDocument.Parse(content);
                }
                catch (JsonException ex) when ((int)statusCode < 400)
                {
                    logger.LogWarning(ex, "BMS {Path} returned an invalid body: {Body}", path, Truncate(content));
                    throw new ExternalServiceException("O rastreador (BMS) devolveu uma resposta inválida.", ex);
                }
                catch (JsonException)
                {
                    // An error page that is not JSON: handled by the status code below.
                }
            }

            // The provider wraps its own refusals in the envelope even with an HTTP 400 (e.g. the 2-second rule).
            if (document is not null && TryReadEnvelope(document.RootElement, out var envelope))
            {
                if (envelope.Status != BmsStatus.Ok)
                {
                    logger.LogWarning("BMS {Path} answered {Status}: {Message}", path, envelope.Status, envelope.Message);
                }

                return envelope;
            }

            if (statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new BmsAnswer(BmsStatus.NotAllowed, null, default);
            }

            if ((int)statusCode >= 400)
            {
                logger.LogWarning("BMS {Path} answered {StatusCode}: {Body}", path, (int)statusCode, Truncate(content));
                throw new ExternalServiceException($"O rastreador (BMS) respondeu com erro ({(int)statusCode}).");
            }

            // No envelope: the payload itself (or nothing).
            return new BmsAnswer(BmsStatus.Ok, null, document is null ? default : document.RootElement.Clone());
        }
        finally
        {
            document?.Dispose();
        }
    }

    /// <summary>An answer is wrapped when it has <c>responseMessage</c> or <c>object</c> next to <c>status</c> (a plain error page has neither).</summary>
    private static bool TryReadEnvelope(JsonElement root, out BmsAnswer answer)
    {
        answer = default;
        if (root.ValueKind != JsonValueKind.Object ||
            !TryGetProperty(root, "status", out var status) ||
            !(TryGetProperty(root, "responseMessage", out var text) | TryGetProperty(root, "object", out var data)))
        {
            return false;
        }

        var message = text.ValueKind == JsonValueKind.String ? text.GetString() : null;
        answer = new BmsAnswer(ParseStatus(status), message, data.ValueKind == JsonValueKind.Undefined ? default : data.Clone());
        return true;
    }

    private static BmsStatus ParseStatus(JsonElement status) =>
        (status.ValueKind == JsonValueKind.String ? status.GetString() : status.ToString())?.Trim().ToUpperInvariant() switch
        {
            "OK" or "VAZIO" => BmsStatus.Ok,
            "INVALIDO" or "INVÁLIDO" => BmsStatus.Invalid,
            "EXPIRADO" => BmsStatus.Expired,
            "NAOPERMITIDO" or "NÃOPERMITIDO" or "NAO_PERMITIDO" => BmsStatus.NotAllowed,
            _ => BmsStatus.Error
        };

    private static string Describe(BmsAnswer answer)
    {
        var detail = string.IsNullOrWhiteSpace(answer.Message) ? null : $": {answer.Message.Trim().TrimEnd('.')}";
        return answer.Status switch
        {
            BmsStatus.Invalid => $"O rastreador (BMS) não aceitou os dados enviados{detail}.",
            BmsStatus.Expired => $"A sessão no rastreador (BMS) expirou{detail}.",
            BmsStatus.NotAllowed => $"O rastreador (BMS) negou o acesso{detail}. Confira o usuário, a senha e as permissões da credencial.",
            _ => $"O rastreador (BMS) não conseguiu atender a requisição{detail}."
        };
    }

    private static bool TryGetProperty(JsonElement owner, string name, out JsonElement value)
    {
        foreach (var property in owner.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    // ------------------------------------------------------------ helpers

    /// <summary>One cache entry per tenant and credential: changing the user, password or App ID logs in again.</summary>
    private static string TokenKey(TrackerCredentials credentials)
    {
        var secret = Encoding.UTF8.GetBytes($"{credentials.Username}\n{credentials.Password}\n{credentials.AppId}");
        return $"artdash:bms-token:{credentials.TenantId:N}:{Convert.ToHexString(SHA256.HashData(secret))}";
    }

    private string Timestamp(DateTime utc)
    {
        var instant = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
        return (options.Value.HistoryInSeconds ? instant.ToUnixTimeSeconds() : instant.ToUnixTimeMilliseconds())
            .ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Ids are numeric in the provider's examples ("veiculoid: 123456"); anything else goes as text.</summary>
    private static object? NumberOrText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null
        : long.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number
        : value.Trim();

    private static string Truncate(string value) => value.Length <= 1000 ? value : value[..1000];

    private enum BmsStatus
    {
        Ok,
        Invalid,
        Expired,
        Error,
        NotAllowed
    }

    private readonly record struct BmsAnswer(BmsStatus Status, string? Message, JsonElement Payload);
}
