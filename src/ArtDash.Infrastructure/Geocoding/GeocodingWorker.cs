using ArtDash.Application.Common.Messaging;
using ArtDash.Application.Features.Geocoding;
using ArtDash.Infrastructure.Options;
using ArtDash.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;

namespace ArtDash.Infrastructure.Geocoding;

/// <summary>
/// Fills in the map positions still missing — orders placed without one (the store checkout rarely has it),
/// customers and the store itself — one tenant after the other, by sending
/// <see cref="GeocodePendingAddressesCommand"/> in a scope bound to the tenant. The geocoder spaces its calls
/// (one per second on the public Nominatim), so each tenant gets a small budget per round.
/// </summary>
internal sealed class GeocodingWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<GeocodingOptions> options,
    TimeProvider clock,
    ILogger<GeocodingWorker> logger) : BackgroundService
{
    /// <summary>Gives the application time to start (and the seed to run) before the first round.</summary>
    private static readonly TimeSpan StartDelay = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled || !settings.WorkerEnabled)
        {
            logger.LogInformation("Geocoding worker is disabled (Geocoding:Enabled / Geocoding:WorkerEnabled)");
            return;
        }

        try
        {
            await Task.Delay(StartDelay, clock, stoppingToken);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(settings.WorkerIntervalSeconds, 15, 3600)), clock);
            do
            {
                try
                {
                    await RunRoundAsync(settings, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "Geocoding round failed");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task RunRoundAsync(GeocodingOptions settings, CancellationToken cancellationToken)
    {
        List<(Guid Id, string Slug)> tenants;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            // Tenants are not tenant-filtered: this is one of the places that looks at all of them.
            tenants = (await db.Tenants.AsNoTracking()
                    .Where(t => t.IsActive)
                    .Select(t => new { t.Id, t.Slug })
                    .ToListAsync(cancellationToken))
                .Select(t => (t.Id, t.Slug))
                .ToList();
        }

        foreach (var (id, slug) in tenants)
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                scope.ServiceProvider.GetRequiredService<ICurrentTenantSetter>().Set(id, slug);
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                await sender.Send(new GeocodePendingAddressesCommand(Math.Clamp(settings.LookupsPerTenantRound, 1, 200)), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Geocoding of tenant {Tenant} failed", slug);
            }
        }
    }
}
