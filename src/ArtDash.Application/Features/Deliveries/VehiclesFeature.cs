using ArtDash.Application.Features.Routing;
using ArtDash.Shared.Contracts.Deliveries;

namespace ArtDash.Application.Features.Deliveries;

// ---------------------------------------------------------------- Vehicles

public sealed record GetVehiclesQuery(bool OnlyActive = false) : IQuery<IReadOnlyList<VehicleDto>>;

internal sealed class GetVehiclesQueryHandler(IApplicationDbContext db) : IQueryHandler<GetVehiclesQuery, IReadOnlyList<VehicleDto>>
{
    public async Task<IReadOnlyList<VehicleDto>> Handle(GetVehiclesQuery query, CancellationToken cancellationToken)
    {
        var vehicles = await db.Vehicles.AsNoTracking()
            .Include(v => v.Driver)
            .WhereIf(query.OnlyActive, v => v.IsActive)
            .OrderBy(v => v.Plate)
            .ToListAsync(cancellationToken);

        var openOrders = await db.Orders.AsNoTracking()
            .Where(o => o.VehicleId != null && RouteAssignment.OpenStatuses.Contains(o.Status))
            .GroupBy(o => o.VehicleId)
            .Select(g => new { VehicleId = g.Key!.Value, Count = g.Count() })
            .ToDictionaryAsync(x => x.VehicleId, x => x.Count, cancellationToken);

        var runs = await VehicleMapper.OpenRunsAsync(db, cancellationToken);

        return vehicles
            .Select(v => VehicleMapper.ToDto(v, openOrders.GetValueOrDefault(v.Id), runs.GetValueOrDefault(v.Id)))
            .ToList();
    }
}

public sealed class SaveVehicleRequestValidator : AbstractValidator<SaveVehicleRequest>
{
    public SaveVehicleRequestValidator()
    {
        RuleFor(x => x.Plate)
            .NotEmpty().WithName("Placa")
            .Must(p => Vehicle.NormalizePlate(p).Length == 7).WithMessage("Placa inválida (ex.: ABC1D23).");
        RuleFor(x => x.Type).IsInEnum();
        RuleFor(x => x.Name).MaximumLength(100).WithName("Nome");
        RuleFor(x => x.Model).MaximumLength(100);
        RuleFor(x => x.CapacityKg).GreaterThan(0).When(x => x.CapacityKg.HasValue);
        RuleFor(x => x.Notes).MaximumLength(500);
        RuleFor(x => x.TrackerId).MaximumLength(50).WithName("ID no rastreador");
        RuleFor(x => x.Color)
            .Matches("^#[0-9A-Fa-f]{6}$").When(x => !string.IsNullOrWhiteSpace(x.Color))
            .WithMessage("Cor inválida (use #RRGGBB).");
        RuleFor(x => x.CoverageArea)
            .Must(a => a.Count == 0 || a.Count >= 3).WithMessage("A área de cobertura precisa de pelo menos 3 pontos no mapa.")
            .Must(a => a.Count <= Vehicle.MaxAreaPoints).WithMessage($"A área de cobertura pode ter no máximo {Vehicle.MaxAreaPoints} pontos.");
        RuleForEach(x => x.CoverageDistricts).MaximumLength(Vehicle.MaxCoverageEntryLength).WithName("Bairro/cidade");
        RuleForEach(x => x.CoverageZipRanges)
            .Must(r => string.IsNullOrWhiteSpace(r) || ZipRange.TryParse(r, out _))
            .WithMessage("Faixa de CEP inválida: use um prefixo (ex.: 045) ou \"04000-000 a 04999-999\".");
    }
}

public sealed record CreateVehicleCommand(SaveVehicleRequest Request) : ICommand<Guid>;

public sealed class CreateVehicleCommandValidator : AbstractValidator<CreateVehicleCommand>
{
    public CreateVehicleCommandValidator() => RuleFor(x => x.Request).SetValidator(new SaveVehicleRequestValidator());
}

internal sealed class CreateVehicleCommandHandler(IApplicationDbContext db) : ICommandHandler<CreateVehicleCommand, Guid>
{
    public async Task<Guid> Handle(CreateVehicleCommand command, CancellationToken cancellationToken)
    {
        await VehicleRules.EnsureUniquePlateAsync(db, command.Request.Plate, null, cancellationToken);
        await VehicleRules.EnsureUniqueTrackerIdAsync(db, command.Request.TrackerId, null, cancellationToken);
        var vehicle = new Vehicle();
        VehicleRules.Apply(vehicle, command.Request);
        db.Vehicles.Add(vehicle);
        await db.SaveChangesAsync(cancellationToken);
        return vehicle.Id;
    }
}

public sealed record UpdateVehicleCommand(Guid Id, SaveVehicleRequest Request) : ICommand;

public sealed class UpdateVehicleCommandValidator : AbstractValidator<UpdateVehicleCommand>
{
    public UpdateVehicleCommandValidator() => RuleFor(x => x.Request).SetValidator(new SaveVehicleRequestValidator());
}

internal sealed class UpdateVehicleCommandHandler(IApplicationDbContext db) : ICommandHandler<UpdateVehicleCommand>
{
    public async Task<Unit> Handle(UpdateVehicleCommand command, CancellationToken cancellationToken)
    {
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Veículo", command.Id);

        await VehicleRules.EnsureUniquePlateAsync(db, command.Request.Plate, command.Id, cancellationToken);
        await VehicleRules.EnsureUniqueTrackerIdAsync(db, command.Request.TrackerId, command.Id, cancellationToken);
        VehicleRules.Apply(vehicle, command.Request);
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

public sealed record DeleteVehicleCommand(Guid Id) : ICommand;

internal sealed class DeleteVehicleCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<DeleteVehicleCommand>
{
    public async Task<Unit> Handle(DeleteVehicleCommand command, CancellationToken cancellationToken)
    {
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Veículo", command.Id);

        var inUse = await db.Deliveries.AnyAsync(
            d => d.VehicleId == command.Id && (d.Status == DeliveryStatus.Planned || d.Status == DeliveryStatus.InProgress),
            cancellationToken);

        if (inUse)
        {
            throw new DomainException("O veículo está em uma entrega planejada ou em andamento.");
        }

        // Its queue goes back to the automatic distribution.
        var queue = await db.Orders
            .Where(o => o.VehicleId == vehicle.Id && o.DeliveryId == null && RouteAssignment.WaitingStatuses.Contains(o.Status))
            .ToListAsync(cancellationToken);
        foreach (var order in queue)
        {
            order.AssignVehicle(null, manual: false);
        }

        vehicle.IsActive = false;
        vehicle.AssignDriver(null);
        vehicle.MarkDeleted(clock.GetUtcNow().UtcDateTime, currentUser.AuditName());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Drivers

public sealed record GetDriversQuery(bool OnlyActive = false) : IQuery<IReadOnlyList<DriverDto>>;

internal sealed class GetDriversQueryHandler(IApplicationDbContext db) : IQueryHandler<GetDriversQuery, IReadOnlyList<DriverDto>>
{
    public async Task<IReadOnlyList<DriverDto>> Handle(GetDriversQuery query, CancellationToken cancellationToken)
    {
        var drivers = await db.Drivers.AsNoTracking()
            .WhereIf(query.OnlyActive, d => d.IsActive)
            .OrderBy(d => d.Name)
            .Select(d => new
            {
                Driver = d,
                IsOnDelivery = db.Deliveries.Any(x => x.DriverId == d.Id && x.Status == DeliveryStatus.InProgress)
            })
            .ToListAsync(cancellationToken);

        var vehicles = await db.Vehicles.AsNoTracking()
            .Where(v => v.DriverId != null)
            .Select(v => new { v.Id, v.Plate, v.Name, v.Type, DriverId = v.DriverId!.Value })
            .ToListAsync(cancellationToken);

        return drivers
            .Select(x =>
            {
                var vehicle = vehicles.FirstOrDefault(v => v.DriverId == x.Driver.Id);
                return new DriverDto(
                    x.Driver.Id,
                    x.Driver.UserId,
                    x.Driver.Name,
                    x.Driver.Phone,
                    x.Driver.LicenseNumber,
                    x.Driver.LicenseCategory,
                    x.Driver.LicenseExpiresOn?.ToDateTime(TimeOnly.MinValue),
                    x.Driver.IsActive,
                    x.IsOnDelivery,
                    vehicle?.Id,
                    vehicle?.Plate,
                    vehicle?.Name,
                    vehicle?.Type);
            })
            .ToList();
    }
}

/// <summary>
/// Moves a driver to a vehicle at any time. The vehicle's driver (if any) takes the driver's previous vehicle,
/// and the open runs of both vehicles follow their new drivers. A vehicle on the road cannot be left without
/// a driver: replace the vehicle of that run first.
/// </summary>
public sealed record AssignDriverCommand(AssignDriverRequest Request) : ICommand;

internal sealed class AssignDriverCommandHandler(IApplicationDbContext db) : ICommandHandler<AssignDriverCommand>
{
    public async Task<Unit> Handle(AssignDriverCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var driver = await db.Drivers.FirstOrDefaultAsync(d => d.Id == request.DriverId, cancellationToken)
            ?? throw new NotFoundException("Motorista", request.DriverId);

        var vehicles = await db.Vehicles
            .Include(v => v.Driver)
            .Where(v => v.DriverId == driver.Id || v.Id == request.VehicleId)
            .ToListAsync(cancellationToken);

        var target = request.VehicleId is { } vehicleId
            ? vehicles.FirstOrDefault(v => v.Id == vehicleId) ?? throw new NotFoundException("Veículo", vehicleId)
            : null;
        var previous = vehicles.Where(v => v.DriverId == driver.Id && v.Id != target?.Id).ToList();

        if (target?.DriverId == driver.Id && previous.Count == 0)
        {
            return Unit.Value;
        }

        if (target is { IsActive: false })
        {
            throw new DomainException($"O veículo {target.Plate} está inativo.");
        }

        var displaced = target?.Driver is { } current && current.Id != driver.Id ? current : null;

        var vehicleIds = previous.Select(v => v.Id).ToList();
        if (target is not null)
        {
            vehicleIds.Add(target.Id);
        }

        var runs = await db.Deliveries
            .Include(d => d.Driver)
            .Include(d => d.Vehicle)
            .Where(d => (d.Status == DeliveryStatus.Planned || d.Status == DeliveryStatus.InProgress) &&
                        (vehicleIds.Contains(d.VehicleId) || d.DriverId == driver.Id))
            .ToListAsync(cancellationToken);

        target?.AssignDriver(driver);

        // The displaced driver takes the vehicle this one leaves (a swap).
        for (var i = 0; i < previous.Count; i++)
        {
            previous[i].AssignDriver(i == 0 ? displaced : null);
        }

        foreach (var run in runs.Where(r => r.VehicleId == target?.Id))
        {
            run.ChangeDriver(driver);
        }

        foreach (var vehicle in previous)
        {
            foreach (var run in runs.Where(r => r.VehicleId == vehicle.Id))
            {
                if (vehicle.Driver is { } replacement)
                {
                    run.ChangeDriver(replacement);
                }
                else if (run.Status == DeliveryStatus.InProgress)
                {
                    throw new DomainException(
                        $"O veículo {vehicle.Plate} está na rota {run.Number} em andamento com {driver.Name}. " +
                        "Troque os motoristas entre dois veículos ou use \"Substituir veículo\" na rota.");
                }
            }
        }

        var onTheRoad = runs.Where(r => r.Status == DeliveryStatus.InProgress && r.DriverId == driver.Id).ToList();
        if (onTheRoad.Count > 1)
        {
            throw new DomainException(
                $"{driver.Name} ficaria com duas rotas em andamento ({string.Join(", ", onTheRoad.Select(r => r.Number))}).");
        }

        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Breakdown: out of service and replacement

/// <summary>What a vehicle carries (runs, queue) and the vehicles that could take over, best first.</summary>
public sealed record GetVehicleTransferPlanQuery(Guid VehicleId) : IQuery<VehicleTransferPlanDto>;

internal sealed class GetVehicleTransferPlanQueryHandler(IApplicationDbContext db, ICurrentTenant currentTenant)
    : IQueryHandler<GetVehicleTransferPlanQuery, VehicleTransferPlanDto>
{
    public async Task<VehicleTransferPlanDto> Handle(GetVehicleTransferPlanQuery query, CancellationToken cancellationToken)
    {
        var vehicle = await db.Vehicles.AsNoTracking().Include(v => v.Driver)
            .FirstOrDefaultAsync(v => v.Id == query.VehicleId, cancellationToken)
            ?? throw new NotFoundException("Veículo", query.VehicleId);

        var settings = await RouteAssignment.GetSettingsAsync(db, currentTenant, cancellationToken);

        var runs = await db.Deliveries.AsNoTracking()
            .Include(d => d.Driver)
            .Include(d => d.Stops)
            .Where(d => d.VehicleId == vehicle.Id && (d.Status == DeliveryStatus.Planned || d.Status == DeliveryStatus.InProgress))
            .OrderBy(d => d.ScheduledFor)
            .ToListAsync(cancellationToken);

        var plannedRunIds = runs.Where(r => r.Status == DeliveryStatus.Planned).Select(r => r.Id).ToList();
        var onTheRoad = runs
            .Where(r => r.Status == DeliveryStatus.InProgress)
            .SelectMany(r => r.Stops.Where(s => s.Status == DeliveryStopStatus.Pending).Select(s => s.OrderId))
            .ToList();

        // One by one: the queue and the planned runs. The orders on the road move with their run.
        var orders = await db.Orders.AsNoTracking()
            .Where(o => (o.VehicleId == vehicle.Id && o.DeliveryId == null && RouteAssignment.WaitingStatuses.Contains(o.Status)) ||
                        (o.DeliveryId != null && plannedRunIds.Contains(o.DeliveryId.Value)))
            .OrderBy(o => o.PlacedAt)
            .ToListAsync(cancellationToken);

        var roadAddresses = await db.Orders.AsNoTracking()
            .Where(o => onTheRoad.Contains(o.Id))
            .Select(o => o.DeliveryAddress)
            .ToListAsync(cancellationToken);

        var routes = await RouteAssignment.LoadRoutesAsync(db, orders.Select(o => o.Id).ToHashSet(), cancellationToken);
        var others = routes.Where(r => r.Vehicle.Id != vehicle.Id && r.Vehicle.IsInService).ToList();
        var runNumbers = runs.ToDictionary(r => r.Id, r => r.Number);

        // The routes as they are now: the per-order suggestions below add orders to copies of them.
        var current = others.ToDictionary(r => r.Vehicle.Id, r => r.Candidate);
        var automatic = RouteAssignment.Automatic(others).Select(r => new VehicleRoute(r.Vehicle, r.Candidate)).ToList();

        // Per-order suggestion: the nearest other route, spread like a batch distribution.
        var transfers = new List<TransferOrderDto>();
        foreach (var order in orders)
        {
            var target = RouteTarget.From(order.DeliveryAddress);
            var best = RouteAllocator.Best(target, automatic.Select(r => r.Candidate), settings.TieToleranceKm);
            if (best is not null && automatic.FirstOrDefault(r => r.Vehicle.Id == best.VehicleId) is { } route)
            {
                route.Candidate = route.Candidate.WithOrder(target.Point);
            }

            transfers.Add(new TransferOrderDto
            {
                OrderId = order.Id,
                Number = order.Number,
                CustomerName = order.CustomerName,
                District = order.DeliveryAddress.District,
                City = order.DeliveryAddress.City,
                Status = order.Status,
                DeliveryId = order.DeliveryId,
                DeliveryNumber = order.DeliveryId is { } runId ? runNumbers.GetValueOrDefault(runId) : null,
                SuggestedVehicleId = best?.VehicleId,
                SuggestedDistanceKm = best?.DistanceKm,
                SuggestedMatch = best?.Match ?? RouteMatch.None
            });
        }

        // Substitutes: how near each route is to the stops the broken vehicle still has to make.
        var stops = orders.Select(o => RouteTarget.From(o.DeliveryAddress))
            .Concat(roadAddresses.Select(RouteTarget.From))
            .ToList();
        var busy = await db.Deliveries.AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.InProgress)
            .Select(d => d.VehicleId)
            .ToListAsync(cancellationToken);

        var substitutes = others
            .Select(r => new SubstituteOptionDto
            {
                VehicleId = r.Vehicle.Id,
                Plate = r.Vehicle.Plate,
                Name = r.Vehicle.Name,
                Type = r.Vehicle.Type,
                Model = r.Vehicle.Model,
                CapacityKg = r.Vehicle.CapacityKg,
                IsReserve = r.Vehicle.IsReserve,
                DriverName = r.Vehicle.Driver?.Name,
                RouteDistanceKm = RouteAllocator.AverageDistanceKm(stops, current[r.Vehicle.Id]),
                OpenOrders = current[r.Vehicle.Id].OpenOrders,
                OnRun = busy.Contains(r.Vehicle.Id)
            })
            // Spare vehicles first, then the nearest routes; on equal footing, the idle and less busy ones.
            .OrderBy(s => s.IsReserve ? 0 : 1)
            .ThenBy(s => s.RouteDistanceKm is null ? 1 : 0)
            .ThenBy(s => s.RouteDistanceKm)
            .ThenBy(s => s.OnRun)
            .ThenBy(s => s.OpenOrders)
            .ToList();

        var openOrders = routes.FirstOrDefault(r => r.Vehicle.Id == vehicle.Id)?.Candidate.OpenOrders ?? 0;
        var activeRun = runs.OrderBy(r => r.Status == DeliveryStatus.InProgress ? 0 : 1).ThenBy(r => r.ScheduledFor).FirstOrDefault();

        return new VehicleTransferPlanDto
        {
            Vehicle = VehicleMapper.ToDto(vehicle, openOrders + orders.Count,
                activeRun is null ? null : new VehicleMapper.OpenRun(activeRun.Id, activeRun.Number, activeRun.Status)),
            Runs = runs.Select(r => new TransferRunDto(
                    r.Id, r.Number, r.Status, r.ScheduledFor, r.Driver.Name,
                    r.Stops.Count(s => s.Status == DeliveryStopStatus.Pending), r.Stops.Count))
                .ToList(),
            Orders = transfers,
            Substitutes = substitutes,
            SuggestedSubstituteId = substitutes.FirstOrDefault(s => !s.OnRun)?.VehicleId ?? substitutes.FirstOrDefault()?.VehicleId
        };
    }
}

/// <summary>
/// A vehicle broke down (or is needed elsewhere): its open runs go to a substitute (the driver goes along) or,
/// for planned runs, are undone and their orders spread; its queue goes where staff chose or to the nearest
/// other route; and the vehicle leaves service until it is marked back.
/// </summary>
public sealed record ReplaceVehicleCommand(Guid VehicleId, ReplaceVehicleRequest Request) : ICommand<ReplaceVehicleResultDto>;

public sealed class ReplaceVehicleCommandValidator : AbstractValidator<ReplaceVehicleCommand>
{
    public ReplaceVehicleCommandValidator()
    {
        RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(300).WithName("Motivo");
        RuleFor(x => x.Request.OrderMoves).Must(m => m.Count <= 1000);
    }
}

internal sealed class ReplaceVehicleCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant, TimeProvider clock)
    : ICommandHandler<ReplaceVehicleCommand, ReplaceVehicleResultDto>
{
    public async Task<ReplaceVehicleResultDto> Handle(ReplaceVehicleCommand command, CancellationToken cancellationToken)
    {
        var request = command.Request;
        var now = clock.GetUtcNow().UtcDateTime;
        var reason = request.Reason.Trim();

        var vehicle = await db.Vehicles.Include(v => v.Driver).FirstOrDefaultAsync(v => v.Id == command.VehicleId, cancellationToken)
            ?? throw new NotFoundException("Veículo", command.VehicleId);

        var runs = await db.Deliveries
            .Include(d => d.Stops)
            .Include(d => d.Driver)
            .Include(d => d.Vehicle)
            .Where(d => d.VehicleId == vehicle.Id && (d.Status == DeliveryStatus.Planned || d.Status == DeliveryStatus.InProgress))
            .ToListAsync(cancellationToken);

        var toMove = runs.Where(r => r.Status == DeliveryStatus.InProgress || !request.RedistributePlannedRuns).ToList();
        var toUndo = runs.Except(toMove).ToList();

        Vehicle? substitute = null;
        if (toMove.Count > 0)
        {
            var substituteId = request.SubstituteVehicleId
                ?? throw new RequestValidationException(nameof(ReplaceVehicleRequest.SubstituteVehicleId),
                    "Escolha o veículo que assume as rotas.");

            if (substituteId == vehicle.Id)
            {
                throw new RequestValidationException(nameof(ReplaceVehicleRequest.SubstituteVehicleId),
                    "Escolha outro veículo para assumir as rotas.");
            }

            substitute = await db.Vehicles.Include(v => v.Driver).FirstOrDefaultAsync(v => v.Id == substituteId, cancellationToken)
                ?? throw new NotFoundException("Veículo", substituteId);
        }

        foreach (var run in toMove)
        {
            await RunVehicleChange.MoveAsync(db, run, substitute!, reason, now, cancellationToken);
        }

        // Planned runs undone: their orders join the queue and are spread below.
        var undoneOrderIds = toUndo.SelectMany(r => r.Stops.Select(s => s.OrderId)).ToHashSet();
        var undoneOrders = await db.Orders.Where(o => undoneOrderIds.Contains(o.Id)).ToListAsync(cancellationToken);
        foreach (var run in toUndo)
        {
            run.Cancel($"Veículo {vehicle.Plate} fora de serviço: {reason}", now);
        }

        foreach (var order in undoneOrders)
        {
            order.UnassignFromDelivery();
            order.AssignVehicle(vehicle.Id, manual: false);
        }

        // The queue: where staff chose, or the nearest other route.
        var queue = await db.Orders
            .Where(o => o.VehicleId == vehicle.Id && o.DeliveryId == null && RouteAssignment.WaitingStatuses.Contains(o.Status))
            .ToListAsync(cancellationToken);
        foreach (var order in undoneOrders.Where(o => queue.All(q => q.Id != o.Id)))
        {
            queue.Add(order);
        }

        var moves = request.OrderMoves.GroupBy(m => m.OrderId).ToDictionary(g => g.Key, g => g.Last().VehicleId);
        var targetIds = moves.Values.Where(v => v is not null).Select(v => v!.Value).Distinct().ToList();
        var targets = await db.Vehicles.Where(v => targetIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id, cancellationToken);

        // A move to the nearest other route is the rule's own choice and stays automatic, so the orders are
        // spread again once the vehicle is back (Redistribuir); a reserve or a farther route is staff's choice.
        var settings = await RouteAssignment.GetSettingsAsync(db, currentTenant, cancellationToken);
        var routes = await RouteAssignment.LoadRoutesAsync(db, queue.Select(o => o.Id).ToHashSet(), cancellationToken);
        var available = routes.Where(r => r.Vehicle.Id != vehicle.Id).ToList();
        var automaticCandidates = RouteAssignment.Automatic(available).Select(r => r.Candidate).ToList();

        var moved = 0;
        var leftover = new List<Order>();
        foreach (var order in queue)
        {
            if (!moves.TryGetValue(order.Id, out var targetId))
            {
                leftover.Add(order);
                continue;
            }

            if (targetId is { } id)
            {
                var target = targets.GetValueOrDefault(id) ?? throw new NotFoundException("Veículo", id);
                if (target.Id == vehicle.Id)
                {
                    continue;
                }

                target.EnsureInService();
            }

            var manual = targetId is { } chosen &&
                !RouteAllocator.IsAmongNearest(RouteTarget.From(order.DeliveryAddress), automaticCandidates, chosen, settings.TieToleranceKm);
            order.AssignVehicle(targetId, manual);
            moved++;
        }

        if (request.MarkOutOfService)
        {
            vehicle.MarkOutOfService(reason, now);

            // Nothing may stay on a vehicle out of service: the rest goes to the nearest other route.
            if (leftover.Count > 0)
            {
                foreach (var order in leftover)
                {
                    order.AssignVehicle(null, manual: false);
                }

                moved += RouteAssignment.AutoAssign(leftover, available, settings.TieToleranceKm).Changed;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return new ReplaceVehicleResultDto(toMove.Count, toUndo.Count, moved);
    }
}

public sealed record ReturnVehicleToServiceCommand(Guid VehicleId) : ICommand;

internal sealed class ReturnVehicleToServiceCommandHandler(IApplicationDbContext db) : ICommandHandler<ReturnVehicleToServiceCommand>
{
    public async Task<Unit> Handle(ReturnVehicleToServiceCommand command, CancellationToken cancellationToken)
    {
        var vehicle = await db.Vehicles.FirstOrDefaultAsync(v => v.Id == command.VehicleId, cancellationToken)
            ?? throw new NotFoundException("Veículo", command.VehicleId);

        vehicle.ReturnToService();
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Shared helpers

internal static class VehicleRules
{
    public static void Apply(Vehicle vehicle, SaveVehicleRequest request)
    {
        vehicle.Plate = Vehicle.NormalizePlate(request.Plate);
        vehicle.Type = request.Type;
        vehicle.Name = request.Name.NullIfWhiteSpace()?.Trim();
        vehicle.Model = request.Model.NullIfWhiteSpace();
        vehicle.CapacityKg = request.CapacityKg;
        vehicle.IsActive = request.IsActive;
        vehicle.Notes = request.Notes.NullIfWhiteSpace();
        vehicle.TrackerId = request.TrackerId.NullIfWhiteSpace()?.Trim();
        vehicle.IsReserve = request.IsReserve;
        vehicle.Color = request.Color.NullIfWhiteSpace()?.Trim().ToUpperInvariant();
        vehicle.SetCoverage(
            request.CoverageArea.Select(p => new GeoPoint(p.Latitude, p.Longitude)),
            request.CoverageDistricts,
            request.CoverageZipRanges);
    }

    public static async Task EnsureUniquePlateAsync(IApplicationDbContext db, string plate, Guid? exceptId, CancellationToken cancellationToken)
    {
        var normalized = Vehicle.NormalizePlate(plate);
        if (await db.Vehicles.AnyAsync(v => v.Plate == normalized && (exceptId == null || v.Id != exceptId), cancellationToken))
        {
            throw new RequestValidationException(nameof(SaveVehicleRequest.Plate), "Já existe um veículo com esta placa.");
        }
    }

    /// <summary>One tracker vehicle feeds one ArtDash vehicle.</summary>
    public static async Task EnsureUniqueTrackerIdAsync(IApplicationDbContext db, string? trackerId, Guid? exceptId, CancellationToken cancellationToken)
    {
        var normalized = trackerId.NullIfWhiteSpace()?.Trim();
        if (normalized is not null &&
            await db.Vehicles.AnyAsync(v => v.TrackerId == normalized && (exceptId == null || v.Id != exceptId), cancellationToken))
        {
            throw new RequestValidationException(nameof(SaveVehicleRequest.TrackerId), "Outro veículo já está vinculado a este ID do rastreador.");
        }
    }
}

internal static class VehicleMapper
{
    public sealed record OpenRun(Guid Id, string Number, DeliveryStatus Status);

    /// <summary>The run each vehicle is on now (in progress first, else the next planned one).</summary>
    public static async Task<Dictionary<Guid, OpenRun>> OpenRunsAsync(IApplicationDbContext db, CancellationToken cancellationToken)
    {
        var runs = await db.Deliveries.AsNoTracking()
            .Where(d => d.Status == DeliveryStatus.Planned || d.Status == DeliveryStatus.InProgress)
            .Select(d => new { d.Id, d.Number, d.Status, d.VehicleId, d.ScheduledFor })
            .ToListAsync(cancellationToken);

        return runs
            .GroupBy(r => r.VehicleId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderBy(r => r.Status == DeliveryStatus.InProgress ? 0 : 1).ThenBy(r => r.ScheduledFor)
                    .Select(r => new OpenRun(r.Id, r.Number, r.Status))
                    .First());
    }

    public static VehicleDto ToDto(Vehicle vehicle, int openOrders, OpenRun? run) => new()
    {
        Id = vehicle.Id,
        Plate = vehicle.Plate,
        Type = vehicle.Type,
        Name = vehicle.Name,
        Model = vehicle.Model,
        CapacityKg = vehicle.CapacityKg,
        IsActive = vehicle.IsActive,
        Notes = vehicle.Notes,
        TrackerId = vehicle.TrackerId,
        IsReserve = vehicle.IsReserve,
        Color = vehicle.Color,
        DriverId = vehicle.DriverId,
        DriverName = vehicle.Driver?.Name,
        OutOfServiceSince = vehicle.OutOfServiceSince,
        OutOfServiceReason = vehicle.OutOfServiceReason,
        CoverageArea = vehicle.CoverageArea.Select(p => new GeoPointDto(p.Latitude, p.Longitude)).ToList(),
        CoverageDistricts = vehicle.CoverageDistricts.ToList(),
        CoverageZipRanges = vehicle.ParsedZipRanges().Select(r => r.ToDisplay()).ToList(),
        OpenOrders = openOrders,
        ActiveDeliveryId = run?.Id,
        ActiveDeliveryNumber = run?.Number,
        ActiveDeliveryStatus = run?.Status
    };
}
