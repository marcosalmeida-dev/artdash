using System.Collections.Concurrent;
using ArtDash.Application.Common.Messaging;
using ArtDash.Application.Features.Tracking;
using ArtDash.Infrastructure.Options;
using ArtDash.Infrastructure.Persistence;
using ArtDash.Shared.Contracts.Tracking;
using Microsoft.Extensions.Hosting;

namespace ArtDash.Infrastructure.Tracking;

/// <summary>
/// Polls the vehicle tracker of every tenant that enabled the integration, each at its own interval, by
/// sending <see cref="SyncTrackerCommand"/> in a scope bound to that tenant. Failures back off
/// exponentially (up to 10 minutes) so a wrong password does not hammer the provider.
/// </summary>
internal sealed class TrackerSyncWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<TrackerOptions> options,
    TimeProvider clock,
    ILogger<TrackerSyncWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan TenantListLifetime = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan NotConfiguredRetry = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(10);
    private const int MaxParallelTenants = 4;

    private readonly ConcurrentDictionary<Guid, Schedule> _schedules = new();
    private IReadOnlyList<TrackedTenant> _tenants = [];
    private DateTime _tenantsLoadedAt = DateTime.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.WorkerEnabled)
        {
            logger.LogInformation("Tracker sync worker is disabled (Tracker:WorkerEnabled=false)");
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(Tick, clock);
            do
            {
                try
                {
                    await RunDueTenantsAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Tracker sync round failed");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task RunDueTenantsAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var tenants = await GetTenantsAsync(now, cancellationToken);

        foreach (var gone in _schedules.Keys.Where(id => tenants.All(t => t.Id != id)).ToList())
        {
            _schedules.TryRemove(gone, out _);
        }

        var due = tenants
            .Where(t => !_schedules.TryGetValue(t.Id, out var schedule) || schedule.NextRunAt <= now)
            .ToList();

        if (due.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(
            due,
            new ParallelOptions { MaxDegreeOfParallelism = MaxParallelTenants, CancellationToken = cancellationToken },
            async (tenant, token) =>
            {
                var result = await SyncAsync(tenant, token);
                _schedules[tenant.Id] = Next(tenant, result, _schedules.GetValueOrDefault(tenant.Id));
            });
    }

    private async Task<TrackerSyncResult> SyncAsync(TrackedTenant tenant, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<ICurrentTenantSetter>().Set(tenant.Id, tenant.Slug);
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();

            var result = await sender.Send(new SyncTrackerCommand(), cancellationToken);
            if (!result.Success)
            {
                logger.LogWarning("Tracker sync of tenant {Tenant} failed: {Error}", tenant.Slug, result.Error);
            }
            else if (result.VehiclesChanged > 0 || result.DeliveryPositions > 0)
            {
                logger.LogDebug(
                    "Tracker sync of tenant {Tenant}: {Vehicles} vehicle(s) changed, {Positions} position(s) fed to delivery runs",
                    tenant.Slug, result.VehiclesChanged, result.DeliveryPositions);
            }

            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Tracker sync of tenant {Tenant} crashed", tenant.Slug);
            return new TrackerSyncResult(true, false, 0, 0, ex.Message);
        }
    }

    private Schedule Next(TrackedTenant tenant, TrackerSyncResult result, Schedule? previous)
    {
        var now = clock.GetUtcNow().UtcDateTime;

        if (!result.Configured)
        {
            return new Schedule(now + NotConfiguredRetry, 0);
        }

        var interval = TimeSpan.FromSeconds(Math.Clamp(
            tenant.PollingIntervalSeconds, TrackerDefaults.MinPollingSeconds, TrackerDefaults.MaxPollingSeconds));

        if (result.Success)
        {
            return new Schedule(now + interval, 0);
        }

        var failures = (previous?.Failures ?? 0) + 1;
        var backoff = TimeSpan.FromTicks(Math.Min(interval.Ticks * (1L << Math.Min(failures, 10)), MaxBackoff.Ticks));
        return new Schedule(now + backoff, failures);
    }

    /// <summary>Active tenants with the integration on (re-read every minute, so enabling it takes effect quickly).</summary>
    private async Task<IReadOnlyList<TrackedTenant>> GetTenantsAsync(DateTime now, CancellationToken cancellationToken)
    {
        if (now - _tenantsLoadedAt < TenantListLifetime)
        {
            return _tenants;
        }

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Tenants are not tenant-filtered: this is the one place that looks at all of them.
        _tenants = await db.Tenants.AsNoTracking()
            .Where(t => t.IsActive && t.Tracker.Enabled)
            .Select(t => new TrackedTenant(t.Id, t.Slug, t.Tracker.PollingIntervalSeconds))
            .ToListAsync(cancellationToken);

        _tenantsLoadedAt = now;
        return _tenants;
    }

    private sealed record TrackedTenant(Guid Id, string Slug, int PollingIntervalSeconds);

    private sealed record Schedule(DateTime NextRunAt, int Failures);
}
