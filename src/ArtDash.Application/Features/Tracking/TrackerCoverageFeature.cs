﻿using ArtDash.Shared.Contracts.Common;
using ArtDash.Shared.Contracts.Deliveries;

namespace ArtDash.Application.Features.Tracking;

/// <summary>
/// A coverage area for a vehicle learned from its tracker history of the last <see cref="Days"/> whole local days (today,
/// still changing, is left out): its
/// delivery stops and the outline around them (<see cref="TrailCoverage"/>). The provider answers one day per
/// call and blocks credentials that read the history too often, so each request reads at most one missing day,
/// and only when the credential's history read is due (one every 3 minutes); the days read are kept in memory.
/// Ask again until <see cref="CoverageSuggestionDto.DaysPending"/> is zero.
/// </summary>
public sealed record SuggestTrackerCoverageQuery(Guid VehicleId, int Days = SuggestTrackerCoverageQuery.DefaultDays) : IQuery<CoverageSuggestionDto>
{
    public const int DefaultDays = 7;
    public const int MaxDays = 30;
}

public sealed class SuggestTrackerCoverageQueryValidator : AbstractValidator<SuggestTrackerCoverageQuery>
{
    public SuggestTrackerCoverageQueryValidator() =>
        RuleFor(x => x.Days).InclusiveBetween(1, SuggestTrackerCoverageQuery.MaxDays).WithName("Dias");
}

internal sealed class SuggestTrackerCoverageQueryHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ISecretProtector protector,
    IVehicleTracker tracker,
    TrackerFleetCache cache,
    TimeProvider clock)
    : IQueryHandler<SuggestTrackerCoverageQuery, CoverageSuggestionDto>
{
    public async Task<CoverageSuggestionDto> Handle(SuggestTrackerCoverageQuery query, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var settings = await TrackerAccess.GetSettingsAsync(db, tenantId, cancellationToken);
        var credentials = TrackerAccess.Credentials(tenantId, settings, protector)
            ?? throw new DomainException("A integração com o rastreador não está configurada.");

        var vehicle = await db.Vehicles.AsNoTracking().FirstOrDefaultAsync(v => v.Id == query.VehicleId, cancellationToken)
            ?? throw new NotFoundException("Veículo", query.VehicleId);

        var fleet = cache.For(tenantId);
        var trackerId = !string.IsNullOrWhiteSpace(vehicle.TrackerId)
            ? vehicle.TrackerId.Trim()
            : fleet.Snapshot().FirstOrDefault(s => vehicle.IsTrackedAs(s.TrackerId, s.Plate))?.TrackerId
              ?? throw new DomainException("O veículo não está vinculado ao rastreador: informe o ID no rastreador ou use a mesma placa.");

        var now = clock.GetUtcNow().UtcDateTime;
        var zone = await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken);
        var today = TenantClock.LocalToday(now, zone).Date;

        // Most recent day first: a request that can read one day reads the newest one missing.
        var positions = new List<TrackerPositionReading>();
        var pending = 0;
        for (var offset = 1; offset <= query.Days; offset++)
        {
            var day = today.AddDays(-offset);
            var fromUtc = TenantTime.StartOfDayUtc(day, zone);
            var toUtc = TenantTime.EndOfDayUtc(day, zone);
            var key = $"{trackerId}|{day:yyyyMMdd}";
            if (fleet.CachedHistory(key, now) is { } cached)
            {
                positions.AddRange(cached);
                continue;
            }

            if (!fleet.TryTakeHistoryRead(now))
            {
                pending++;
                continue;
            }

            var read = await tracker.GetHistoryAsync(credentials, trackerId, fromUtc, toUtc, cancellationToken);
            fleet.CacheHistory(key, read, now);
            positions.AddRange(read);
        }

        var store = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => new { t.Address.Latitude, t.Address.Longitude })
            .FirstOrDefaultAsync(cancellationToken);

        var samples = positions
            .Where(p => p.IsUsable)
            .Select(p => new TrailSample(new GeoPoint(p.Latitude, p.Longitude), p.RecordedAt, p.SpeedKmh, p.Ignition))
            .DistinctBy(s => s.RecordedAt)
            .ToList();

        var stops = TrailCoverage.DeliveryStops(TrailCoverage.FindStops(samples), GeoPoint.From(store?.Latitude, store?.Longitude));
        var area = TrailCoverage.Area(stops.Select(s => s.Point).ToList());

        return new CoverageSuggestionDto(
            trackerId,
            TenantTime.StartOfDayUtc(today.AddDays(-query.Days), zone),
            TenantTime.StartOfDayUtc(today, zone),
            query.Days - pending,
            pending,
            pending > 0 ? fleet.NextHistoryReadAt : null,
            samples.Count,
            stops.Select(s => new CoverageStopDto(s.Point.Latitude, s.Point.Longitude, s.ArrivedAt, (int)Math.Round(s.Duration.TotalMinutes))).ToList(),
            area.Select(p => new GeoPointDto(p.Latitude, p.Longitude)).ToList());
    }
}
