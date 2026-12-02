using ArtDash.Shared.Contracts.Deliveries;
using ArtDash.Shared.Contracts.Tracking;
using Microsoft.Extensions.Logging;

namespace ArtDash.Application.Features.Tracking;

// Vehicle tracker integration (BMS Rastreamento). Two uses:
//  - the live fleet page: every vehicle of the tracker account, moving in real time;
//  - the delivery runs: positions of a linked vehicle on a run in progress move that run on the live map,
//    on the run detail and on the customers' tracking page, exactly like the driver's phone does.

// ---------------------------------------------------------------- Settings (admin)

public sealed record GetTrackerSettingsQuery : IQuery<TrackerSettingsDto>;

internal sealed class GetTrackerSettingsQueryHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : IQueryHandler<GetTrackerSettingsQuery, TrackerSettingsDto>
{
    public async Task<TrackerSettingsDto> Handle(GetTrackerSettingsQuery query, CancellationToken cancellationToken)
    {
        var settings = await TrackerAccess.GetSettingsAsync(db, currentTenant.RequiredId(), cancellationToken);
        return new TrackerSettingsDto
        {
            Enabled = settings.Enabled,
            Username = settings.Username,
            HasPassword = !string.IsNullOrWhiteSpace(settings.PasswordProtected),
            AppId = settings.AppId,
            PollingIntervalSeconds = settings.PollingIntervalSeconds,
            FeedDeliveries = settings.FeedDeliveries,
            OfflineAfterMinutes = settings.OfflineAfterMinutes
        };
    }
}

public sealed record UpdateTrackerSettingsCommand(TrackerSettingsDto Request) : ICommand;

public sealed class UpdateTrackerSettingsCommandValidator : AbstractValidator<UpdateTrackerSettingsCommand>
{
    public UpdateTrackerSettingsCommandValidator()
    {
        RuleFor(x => x.Request.Username).MaximumLength(150);
        RuleFor(x => x.Request.Username).NotEmpty().WithName("Usuário").When(x => x.Request.Enabled);
        RuleFor(x => x.Request.Password).MaximumLength(200);
        RuleFor(x => x.Request.AppId).MaximumLength(100);
        RuleFor(x => x.Request.PollingIntervalSeconds)
            .InclusiveBetween(TrackerDefaults.MinPollingSeconds, TrackerDefaults.MaxPollingSeconds)
            .WithName("Intervalo de atualização");
        RuleFor(x => x.Request.OfflineAfterMinutes).InclusiveBetween(5, 24 * 60).WithName("Tempo sem sinal");
    }
}

internal sealed class UpdateTrackerSettingsCommandHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ISecretProtector protector,
    TrackerFleetCache cache)
    : ICommandHandler<UpdateTrackerSettingsCommand>
{
    public async Task<Unit> Handle(UpdateTrackerSettingsCommand command, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var tenant = await db.Tenants.FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken)
            ?? throw new NotFoundException("Empresa", tenantId);

        var request = command.Request;
        var current = tenant.Tracker;

        // The password is write-only: an empty field keeps what is stored.
        var password = string.IsNullOrWhiteSpace(request.Password)
            ? current.PasswordProtected
            : protector.Protect(request.Password.Trim());

        if (request.Enabled && string.IsNullOrWhiteSpace(password))
        {
            throw new RequestValidationException(nameof(TrackerSettingsDto.Password), "Informe a senha do rastreador.");
        }

        var accountChanged =
            !string.Equals(current.Username, request.Username.NullIfWhiteSpace(), StringComparison.Ordinal) ||
            !string.Equals(current.AppId, request.AppId.NullIfWhiteSpace(), StringComparison.Ordinal) ||
            !string.IsNullOrWhiteSpace(request.Password) ||
            current.Enabled != request.Enabled;

        tenant.Tracker = new TenantTrackerSettings
        {
            Enabled = request.Enabled,
            Username = request.Username.NullIfWhiteSpace(),
            PasswordProtected = password,
            AppId = request.AppId.NullIfWhiteSpace(),
            PollingIntervalSeconds = request.PollingIntervalSeconds,
            FeedDeliveries = request.FeedDeliveries,
            OfflineAfterMinutes = request.OfflineAfterMinutes
        };

        await db.SaveChangesAsync(cancellationToken);

        if (accountChanged)
        {
            // Another account (or none): the vehicles in memory belong to the old one.
            cache.Reset(tenantId);
        }

        return Unit.Value;
    }
}

/// <summary>
/// Logs in and lists the vehicles with the credentials typed in the form (not saved yet). An empty
/// password uses the stored one.
/// </summary>
public sealed record TestTrackerConnectionCommand(TrackerSettingsDto Request) : ICommand<TrackerConnectionTestDto>;

internal sealed class TestTrackerConnectionCommandHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ISecretProtector protector,
    IVehicleTracker tracker)
    : ICommandHandler<TestTrackerConnectionCommand, TrackerConnectionTestDto>
{
    public async Task<TrackerConnectionTestDto> Handle(TestTrackerConnectionCommand command, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var request = command.Request;
        var stored = await TrackerAccess.GetSettingsAsync(db, tenantId, cancellationToken);

        var username = request.Username.NullIfWhiteSpace();
        var password = request.Password.NullIfWhiteSpace() ?? protector.Unprotect(stored.PasswordProtected);

        if (username is null || password is null)
        {
            return new TrackerConnectionTestDto(false, "Informe o usuário e a senha do rastreador.", 0);
        }

        try
        {
            var vehicles = await tracker.GetVehiclesAsync(
                new TrackerCredentials(tenantId, username, password, request.AppId.NullIfWhiteSpace()), cancellationToken);

            return new TrackerConnectionTestDto(true, $"Conexão estabelecida: {vehicles.Count} veículo(s) na conta.", vehicles.Count);
        }
        catch (ExternalServiceException ex)
        {
            return new TrackerConnectionTestDto(false, ex.Message, 0);
        }
    }
}

// ---------------------------------------------------------------- Live fleet (staff)

/// <summary>Every vehicle of the tracker account with its last position (live fleet page).</summary>
public sealed record GetTrackerFleetQuery : IQuery<TrackerFleetDto>;

internal sealed class GetTrackerFleetQueryHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ISecretProtector protector,
    IVehicleTracker tracker,
    TrackerFleetCache cache,
    TimeProvider clock)
    : IQueryHandler<GetTrackerFleetQuery, TrackerFleetDto>
{
    /// <summary>Older than this, the page reads the tracker itself (worker off or failing).</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromSeconds(30);

    public async Task<TrackerFleetDto> Handle(GetTrackerFleetQuery query, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var settings = await TrackerAccess.GetSettingsAsync(db, tenantId, cancellationToken);
        var credentials = TrackerAccess.Credentials(tenantId, settings, protector);

        if (credentials is null)
        {
            return new TrackerFleetDto { Configured = false, OfflineAfterMinutes = settings.OfflineAfterMinutes };
        }

        var fleet = cache.For(tenantId);
        var now = clock.GetUtcNow().UtcDateTime;

        var stale = !fleet.IsLoaded || fleet.SyncedAt is not { } synced || now - synced > StaleAfter;

        // While the tracker keeps failing, show the error instead of calling it again on every page load.
        if (stale && !fleet.FailedRecently(now, RetryAfterFailure))
        {
            try
            {
                await TrackerSync.FullRefreshAsync(tracker, credentials, fleet, now, cancellationToken);
            }
            catch (ExternalServiceException ex)
            {
                // Show what is in memory (if anything) together with the error.
                fleet.MarkError(ex.Message, now);
            }
        }

        var vehicles = await TrackerSync.ToDtosAsync(db, fleet.Snapshot(), cancellationToken);

        return new TrackerFleetDto
        {
            Configured = true,
            OfflineAfterMinutes = settings.OfflineAfterMinutes,
            SyncedAt = fleet.SyncedAt,
            LastError = fleet.LastError,
            Vehicles = vehicles
                .OrderBy(v => v.Plate ?? v.Description ?? v.TrackerId, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };
    }
}

/// <summary>
/// The path of one tracker vehicle on a local calendar day (today by default), from the tracker's history.
/// Cached for 3 minutes per vehicle and day: the provider blocks credentials that poll the history.
/// </summary>
public sealed record GetTrackerTrailQuery(string TrackerId, DateTime? Date) : IQuery<IReadOnlyList<TrailPointDto>>;

public sealed class GetTrackerTrailQueryValidator : AbstractValidator<GetTrackerTrailQuery>
{
    public GetTrackerTrailQueryValidator() => RuleFor(x => x.TrackerId).NotEmpty().MaximumLength(50);
}

internal sealed class GetTrackerTrailQueryHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ISecretProtector protector,
    IVehicleTracker tracker,
    TrackerFleetCache cache,
    TimeProvider clock)
    : IQueryHandler<GetTrackerTrailQuery, IReadOnlyList<TrailPointDto>>
{
    private const int MaxPoints = 3000;

    public async Task<IReadOnlyList<TrailPointDto>> Handle(GetTrackerTrailQuery query, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var settings = await TrackerAccess.GetSettingsAsync(db, tenantId, cancellationToken);
        var credentials = TrackerAccess.Credentials(tenantId, settings, protector)
            ?? throw new DomainException("A integração com o rastreador não está configurada.");

        var now = clock.GetUtcNow().UtcDateTime;
        var zone = await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken);
        var day = (query.Date ?? TenantClock.LocalToday(now, zone)).Date;
        var fromUtc = TenantTime.StartOfDayUtc(day, zone);
        var toUtc = TenantTime.EndOfDayUtc(day, zone);

        if (fromUtc > now)
        {
            return [];
        }

        if (toUtc > now)
        {
            toUtc = now;
        }

        var trackerId = query.TrackerId.Trim();
        var fleet = cache.For(tenantId);
        var key = $"{trackerId}|{day:yyyyMMdd}";
        if (fleet.CachedTrail(key, now) is { } cached)
        {
            return cached;
        }

        var positions = await tracker.GetHistoryAsync(credentials, trackerId, fromUtc, toUtc, cancellationToken);
        var points = positions
            .Where(p => p.IsUsable && p.RecordedAt >= fromUtc && p.RecordedAt <= toUtc)
            .DistinctBy(p => p.RecordedAt)
            .OrderBy(p => p.RecordedAt)
            .TakeLast(MaxPoints)
            .Select(p => new TrailPointDto(p.Latitude, p.Longitude, p.RecordedAt))
            .ToList();

        fleet.CacheTrail(key, points, now);
        return points;
    }
}

// ---------------------------------------------------------------- Sync (background worker)

/// <summary>
/// One polling round for the current tenant: reads the tracker's online queue (and, every few minutes, the
/// last position of every vehicle), updates the fleet in memory, pushes the changes to the staff and feeds
/// the delivery runs in progress. Never throws for tracker failures: they are reported in the result.
/// </summary>
public sealed record SyncTrackerCommand : ICommand<TrackerSyncResult>;

/// <param name="Configured">False when the tenant has no usable tracker credentials (nothing was done).</param>
public sealed record TrackerSyncResult(bool Configured, bool Success, int VehiclesChanged, int DeliveryPositions, string? Error = null);

internal sealed class SyncTrackerCommandHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ISecretProtector protector,
    IVehicleTracker tracker,
    TrackerFleetCache cache,
    IRealtimeNotifier notifier,
    TimeProvider clock,
    ILogger<SyncTrackerCommandHandler> logger)
    : ICommandHandler<SyncTrackerCommand, TrackerSyncResult>
{
    /// <summary>How often the worker also reads the last position of every vehicle (new vehicles, missed queue blocks).</summary>
    private static readonly TimeSpan FullRefreshEvery = TimeSpan.FromMinutes(5);

    public async Task<TrackerSyncResult> Handle(SyncTrackerCommand command, CancellationToken cancellationToken)
    {
        var tenantId = currentTenant.RequiredId();
        var settings = await TrackerAccess.GetSettingsAsync(db, tenantId, cancellationToken);
        var credentials = TrackerAccess.Credentials(tenantId, settings, protector);

        if (credentials is null)
        {
            return new TrackerSyncResult(false, true, 0, 0);
        }

        var fleet = cache.For(tenantId);
        var now = clock.GetUtcNow().UtcDateTime;
        var readings = new List<TrackerVehicleReading>();
        var changed = new Dictionary<string, TrackerVehicleState>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (fleet.NeedsFullRefresh(now, FullRefreshEvery))
            {
                var all = await tracker.GetLastPositionsAsync(credentials, cancellationToken);
                readings.AddRange(all);
                foreach (var state in fleet.Apply(all, fullRefresh: true, now))
                {
                    changed[state.TrackerId] = state;
                }
            }

            var fresh = await tracker.GetNewPositionsAsync(credentials, cancellationToken);
            readings.AddRange(fresh);
            foreach (var state in fleet.Apply(fresh, fullRefresh: false, now))
            {
                changed[state.TrackerId] = state;
            }
        }
        catch (ExternalServiceException ex)
        {
            fleet.MarkError(ex.Message, now);
            return new TrackerSyncResult(true, false, 0, 0, ex.Message);
        }

        if (changed.Count > 0)
        {
            var vehicles = await TrackerSync.ToDtosAsync(db, changed.Values.ToList(), cancellationToken);
            await notifier.TrackerUpdatedAsync(tenantId, new TrackerUpdateMessage(vehicles, now), cancellationToken);
        }

        var fed = settings.FeedDeliveries
            ? await FeedDeliveriesAsync(tenantId, readings, now, cancellationToken)
            : 0;

        return new TrackerSyncResult(true, true, changed.Count, fed);
    }

    /// <summary>
    /// Records the tracker positions of every linked vehicle on a run in progress, as if the driver's phone had
    /// sent them: same aggregate method, same trail table, same realtime event (staff and tracked orders).
    /// Only positions taken after the run started and newer than the run's last position are used, so the
    /// phone and the tracker can both report without duplicating points.
    /// </summary>
    private async Task<int> FeedDeliveriesAsync(Guid tenantId, List<TrackerVehicleReading> readings, DateTime now, CancellationToken cancellationToken)
    {
        if (readings.Count == 0 || readings.All(r => r.Positions.Count == 0))
        {
            return 0;
        }

        var deliveries = await db.Deliveries
            .Include(d => d.Stops)
            .Include(d => d.Driver)
            .Include(d => d.Vehicle)
            .Where(d => d.Status == DeliveryStatus.InProgress)
            .ToListAsync(cancellationToken);

        if (deliveries.Count == 0)
        {
            return 0;
        }

        // One entry per tracker vehicle, with the positions of the full read and of the queue together.
        var byVehicle = readings
            .GroupBy(r => r.TrackerId, StringComparer.OrdinalIgnoreCase)
            .Select(g => new TrackerVehicleReading(
                g.Key,
                g.Select(r => r.Plate).FirstOrDefault(p => p is not null),
                null,
                null,
                null,
                g.SelectMany(r => r.Positions).ToList()))
            .ToList();

        var updates = new List<(Delivery Delivery, TrackerPositionReading Position)>();
        var total = 0;

        foreach (var delivery in deliveries)
        {
            var match = byVehicle.FirstOrDefault(r => delivery.Vehicle.IsTrackedAs(r.TrackerId, r.Plate));
            if (match is null)
            {
                continue;
            }

            var startedAt = delivery.StartedAt ?? delivery.ScheduledFor;
            var positions = match.Positions
                .Where(p => p.IsUsable && p.RecordedAt >= startedAt && p.RecordedAt <= now.AddMinutes(2))
                .Where(p => delivery.LastPositionAt is null || p.RecordedAt > delivery.LastPositionAt)
                .DistinctBy(p => p.RecordedAt)
                .OrderBy(p => p.RecordedAt)
                .ToList();

            if (positions.Count == 0)
            {
                continue;
            }

            foreach (var position in positions)
            {
                delivery.RecordPosition(position.Latitude, position.Longitude, position.SpeedKmh, position.Heading, position.RecordedAt);
                db.VehiclePositions.Add(new VehiclePosition(
                    delivery.Id, delivery.DriverId, delivery.VehicleId,
                    position.Latitude, position.Longitude, null, position.SpeedKmh, position.Heading, position.RecordedAt));
            }

            updates.Add((delivery, positions[^1]));
            total += positions.Count;
        }

        if (updates.Count == 0)
        {
            return 0;
        }

        await db.SaveChangesAsync(cancellationToken);

        foreach (var (delivery, position) in updates)
        {
            var dto = new VehiclePositionDto(
                delivery.Id, delivery.Number, position.Latitude, position.Longitude, position.SpeedKmh, position.Heading,
                position.RecordedAt, delivery.Driver.Name, delivery.Vehicle.Plate, delivery.Vehicle.Type,
                delivery.Vehicle.Name, delivery.Vehicle.Model);

            var trackedOrders = delivery.Stops
                .Where(s => s.Status == DeliveryStopStatus.Pending)
                .Select(s => s.OrderId)
                .ToList();

            await notifier.PositionUpdatedAsync(tenantId, dto, trackedOrders, cancellationToken);
        }

        logger.LogDebug("Tracker fed {Count} position(s) into {Runs} delivery run(s)", total, updates.Count);
        return total;
    }
}

// ---------------------------------------------------------------- Shared helpers

internal static class TrackerAccess
{
    public static async Task<TenantTrackerSettings> GetSettingsAsync(IApplicationDbContext db, Guid tenantId, CancellationToken cancellationToken) =>
        await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId)
            .Select(t => t.Tracker)
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("Empresa", tenantId);

    /// <summary>Usable credentials, or null when the integration is off, incomplete or the password cannot be read.</summary>
    public static TrackerCredentials? Credentials(Guid tenantId, TenantTrackerSettings settings, ISecretProtector protector)
    {
        if (!settings.IsConfigured)
        {
            return null;
        }

        var password = protector.Unprotect(settings.PasswordProtected);
        return password is null ? null : new TrackerCredentials(tenantId, settings.Username!, password, settings.AppId);
    }
}

internal static class TrackerSync
{
    /// <summary>Reads the last position of every vehicle. Concurrent callers wait and reuse the result.</summary>
    public static async Task FullRefreshAsync(
        IVehicleTracker tracker,
        TrackerCredentials credentials,
        TenantFleet fleet,
        DateTime now,
        CancellationToken cancellationToken)
    {
        await fleet.RefreshGate.WaitAsync(cancellationToken);
        try
        {
            // Somebody else refreshed while this call waited for the gate.
            if (fleet.LastFullRefreshAt is { } at && now - at < TimeSpan.FromSeconds(30))
            {
                return;
            }

            var readings = await tracker.GetLastPositionsAsync(credentials, cancellationToken);
            fleet.Apply(readings, fullRefresh: true, now);
        }
        finally
        {
            fleet.RefreshGate.Release();
        }
    }

    /// <summary>Adds the ArtDash side (vehicle, run in progress, driver) to the tracker vehicles.</summary>
    public static async Task<List<TrackedVehicleDto>> ToDtosAsync(
        IApplicationDbContext db,
        IReadOnlyList<TrackerVehicleState> states,
        CancellationToken cancellationToken)
    {
        if (states.Count == 0)
        {
            return [];
        }

        var vehicles = await db.Vehicles.AsNoTracking().Include(v => v.Driver).ToListAsync(cancellationToken);
        var runs = await db.Deliveries.AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.InProgress)
            .Select(d => new { d.Id, d.Number, d.VehicleId, DriverName = d.Driver.Name })
            .ToListAsync(cancellationToken);

        return states.Select(state =>
        {
            // An explicit tracker id wins over a plate match.
            var vehicle = vehicles.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v.TrackerId) && v.IsTrackedAs(state.TrackerId, state.Plate))
                          ?? vehicles.FirstOrDefault(v => v.IsTrackedAs(state.TrackerId, state.Plate));
            var run = vehicle is null ? null : runs.FirstOrDefault(r => r.VehicleId == vehicle.Id);
            var position = state.Position;

            return new TrackedVehicleDto
            {
                TrackerId = state.TrackerId,
                Plate = state.Plate,
                Description = state.Description,
                Fleet = state.Fleet,
                Latitude = position?.Latitude,
                Longitude = position?.Longitude,
                SpeedKmh = position?.SpeedKmh,
                Heading = position?.Heading,
                Ignition = position?.Ignition,
                RecordedAt = position?.RecordedAt,
                Address = position?.Address,
                EventName = position?.EventName,
                TrackerDriverName = state.DriverName,
                VehicleId = vehicle?.Id,
                VehicleType = vehicle?.Type,
                VehicleName = vehicle?.Name,
                VehicleModel = vehicle?.Model,
                DeliveryId = run?.Id,
                DeliveryNumber = run?.Number,
                DriverName = run?.DriverName ?? vehicle?.Driver?.Name
            };
        }).ToList();
    }
}
