using System.Collections.Concurrent;
using ArtDash.Shared.Contracts.Deliveries;

namespace ArtDash.Application.Features.Tracking;

/// <summary>
/// Last known state of every tracked vehicle, per tenant, kept in memory (singleton). It is fed by the
/// sync worker (online queue + periodic full reads) and read by the live fleet page, so opening the page
/// costs no call to the tracker while the worker is running. Like SignalR without a backplane, it
/// assumes a single application instance.
/// </summary>
internal sealed class TrackerFleetCache
{
    private readonly ConcurrentDictionary<Guid, TenantFleet> _fleets = new();

    public TenantFleet For(Guid tenantId) => _fleets.GetOrAdd(tenantId, _ => new TenantFleet());

    /// <summary>Forgets a tenant's fleet (credentials changed: it may be another account).</summary>
    public void Reset(Guid tenantId) => _fleets.TryRemove(tenantId, out _);
}

/// <summary>Last state of one tracker vehicle.</summary>
internal sealed record TrackerVehicleState(
    string TrackerId,
    string? Plate,
    string? Description,
    string? Fleet,
    string? DriverName,
    TrackerPositionReading? Position);

internal sealed class TenantFleet
{
    /// <summary>The tracker asks not to read the history of the same vehicle more often than this.</summary>
    private static readonly TimeSpan TrailCacheDuration = TimeSpan.FromMinutes(3);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, TrackerVehicleState> _vehicles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTime FetchedAt, IReadOnlyList<TrailPointDto> Points)> _trails = new();

    /// <summary>
    /// Days of history read to learn routes. A past day never changes, and reading weeks of history costs one call
    /// per vehicle and day (the provider answers one day per call), so they are kept for a day.
    /// </summary>
    private static readonly TimeSpan HistoryCacheDuration = TimeSpan.FromHours(24);

    /// <summary>Route learning reads the history at most this often for the whole credential (the safe reading of the provider's rule).</summary>
    public static readonly TimeSpan HistoryReadSpacing = TimeSpan.FromMinutes(3);

    private readonly ConcurrentDictionary<string, (DateTime FetchedAt, IReadOnlyList<TrackerPositionReading> Positions)> _histories = new();
    private DateTime _nextHistoryRead = DateTime.MinValue;

    /// <summary>Serializes full reads so several pages opening together make one call.</summary>
    public SemaphoreSlim RefreshGate { get; } = new(1, 1);

    public DateTime? LastFullRefreshAt { get; private set; }

    public DateTime? SyncedAt { get; private set; }

    public string? LastError { get; private set; }

    public DateTime? LastErrorAt { get; private set; }

    public bool IsLoaded => LastFullRefreshAt is not null;

    public IReadOnlyList<TrackerVehicleState> Snapshot()
    {
        lock (_lock)
        {
            return _vehicles.Values.ToList();
        }
    }

    /// <summary>
    /// Merges what the tracker reported and returns the vehicles that changed (new vehicle, new metadata or
    /// a newer position). A full read also drops vehicles the account no longer has.
    /// </summary>
    public IReadOnlyList<TrackerVehicleState> Apply(IEnumerable<TrackerVehicleReading> readings, bool fullRefresh, DateTime now)
    {
        var changed = new Dictionary<string, TrackerVehicleState>(StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        lock (_lock)
        {
            foreach (var reading in readings.Where(r => !string.IsNullOrWhiteSpace(r.TrackerId)))
            {
                seen.Add(reading.TrackerId);
                var latest = reading.Latest;
                _vehicles.TryGetValue(reading.TrackerId, out var current);

                var position = current?.Position;
                if (latest is not null && (position is null || latest.RecordedAt > position.RecordedAt))
                {
                    position = latest;
                }

                var next = new TrackerVehicleState(
                    reading.TrackerId,
                    reading.Plate ?? current?.Plate,
                    reading.Description ?? current?.Description,
                    reading.Fleet ?? current?.Fleet,
                    position?.DriverName ?? reading.DriverName ?? current?.DriverName,
                    position);

                if (current != next)
                {
                    _vehicles[reading.TrackerId] = next;
                    changed[reading.TrackerId] = next;
                }
            }

            if (fullRefresh && seen.Count > 0)
            {
                foreach (var gone in _vehicles.Keys.Where(k => !seen.Contains(k)).ToList())
                {
                    _vehicles.Remove(gone);
                }
            }

            if (fullRefresh)
            {
                LastFullRefreshAt = now;
            }

            SyncedAt = now;
            LastError = null;
            LastErrorAt = null;
        }

        return changed.Values.ToList();
    }

    public void MarkError(string message, DateTime now)
    {
        lock (_lock)
        {
            LastError = message;
            LastErrorAt = now;
        }
    }

    /// <summary>Whether a read failed within <paramref name="window"/>: callers should not retry yet.</summary>
    public bool FailedRecently(DateTime now, TimeSpan window) => LastError is not null && LastErrorAt is { } at && now - at < window;

    public bool NeedsFullRefresh(DateTime now, TimeSpan maxAge) =>
        LastFullRefreshAt is not { } at || now - at >= maxAge;

    public IReadOnlyList<TrailPointDto>? CachedTrail(string key, DateTime now) =>
        _trails.TryGetValue(key, out var entry) && now - entry.FetchedAt < TrailCacheDuration ? entry.Points : null;

    public IReadOnlyList<TrackerPositionReading>? CachedHistory(string key, DateTime now) =>
        _histories.TryGetValue(key, out var entry) && now - entry.FetchedAt < HistoryCacheDuration ? entry.Positions : null;

    /// <summary>When route learning may read the history again.</summary>
    public DateTime NextHistoryReadAt
    {
        get
        {
            lock (_lock)
            {
                return _nextHistoryRead;
            }
        }
    }

    /// <summary>Takes the next history read of the credential, if it is due; the next one comes <see cref="HistoryReadSpacing"/> later.</summary>
    public bool TryTakeHistoryRead(DateTime now)
    {
        lock (_lock)
        {
            if (now < _nextHistoryRead)
            {
                return false;
            }

            _nextHistoryRead = now + HistoryReadSpacing;
            return true;
        }
    }

    public void CacheHistory(string key, IReadOnlyList<TrackerPositionReading> positions, DateTime now)
    {
        _histories[key] = (now, positions);

        foreach (var stale in _histories.Where(h => now - h.Value.FetchedAt >= HistoryCacheDuration).Select(h => h.Key).ToList())
        {
            _histories.TryRemove(stale, out _);
        }
    }

    public void CacheTrail(string key, IReadOnlyList<TrailPointDto> points, DateTime now)
    {
        _trails[key] = (now, points);

        foreach (var stale in _trails.Where(t => now - t.Value.FetchedAt >= TrailCacheDuration).Select(t => t.Key).ToList())
        {
            _trails.TryRemove(stale, out _);
        }
    }
}
