using ArtDash.Application.Features.Customers;
using ArtDash.Shared.Contracts.Loyalty;

namespace ArtDash.Application.Features.Loyalty;

// Loyalty (points) programs. Only admins manage them — the controller says so and every admin handler checks it
// again, since managers are staff too. Customers only read their own score in the programs running today.
//
// The score is derived, not stored: delivered orders of the customer placed inside the program's window add up
// (R$ of products or quantity of the chosen products) and every full step earns points; manual entries
// (LoyaltyAdjustment) are added on top. Cancelled or undelivered orders therefore never count, and changing a
// program's rule or window recounts every customer.

// ---------------------------------------------------------------- Queries (admin)

public sealed record GetLoyaltyProgramsQuery : IQuery<IReadOnlyList<LoyaltyProgramDto>>;

internal sealed class GetLoyaltyProgramsQueryHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IQueryHandler<GetLoyaltyProgramsQuery, IReadOnlyList<LoyaltyProgramDto>>
{
    public async Task<IReadOnlyList<LoyaltyProgramDto>> Handle(GetLoyaltyProgramsQuery query, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var programs = await db.LoyaltyPrograms.AsNoTracking().ToListAsync(cancellationToken);
        var calendar = await LoyaltyLedger.CalendarAsync(db, currentTenant, clock, cancellationToken);
        var products = await LoyaltyLedger.ProductNamesAsync(db, programs.SelectMany(p => p.ProductIds), onlyActive: false, cancellationToken);

        // Running programs first, then the ones about to start, paused and finished; newest first inside each group.
        return programs
            .Select(p => LoyaltyMapper.ToDto(p, calendar.Today, products))
            .OrderBy(p => p.Status switch
            {
                LoyaltyProgramStatus.Active => 0,
                LoyaltyProgramStatus.Scheduled => 1,
                LoyaltyProgramStatus.Paused => 2,
                _ => 3
            })
            .ThenByDescending(p => p.StartsOn)
            .ThenBy(p => p.Name)
            .ToList();
    }
}

public sealed record GetLoyaltyProgramQuery(Guid Id) : IQuery<LoyaltyProgramDto>;

internal sealed class GetLoyaltyProgramQueryHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IQueryHandler<GetLoyaltyProgramQuery, LoyaltyProgramDto>
{
    public async Task<LoyaltyProgramDto> Handle(GetLoyaltyProgramQuery query, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var program = await LoyaltyRules.FindAsync(db, query.Id, cancellationToken);
        var calendar = await LoyaltyLedger.CalendarAsync(db, currentTenant, clock, cancellationToken);
        var products = await LoyaltyLedger.ProductNamesAsync(db, program.ProductIds, onlyActive: false, cancellationToken);
        return LoyaltyMapper.ToDto(program, calendar.Today, products);
    }
}

/// <summary>Every customer with something in the program (orders that count or manual entries), best score first.</summary>
public sealed record GetLoyaltyStandingsQuery(Guid ProgramId) : IQuery<IReadOnlyList<LoyaltyStandingDto>>;

internal sealed class GetLoyaltyStandingsQueryHandler(IApplicationDbContext db, ICurrentTenant currentTenant, ICurrentUser currentUser)
    : IQueryHandler<GetLoyaltyStandingsQuery, IReadOnlyList<LoyaltyStandingDto>>
{
    public async Task<IReadOnlyList<LoyaltyStandingDto>> Handle(GetLoyaltyStandingsQuery query, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var program = await LoyaltyRules.FindAsync(db, query.ProgramId, cancellationToken);
        var zone = await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken);
        var accumulated = await LoyaltyLedger.AccumulatedAsync(db, program, zone, customerId: null, cancellationToken);
        var adjusted = await LoyaltyLedger.AdjustmentsAsync(db, program.Id, customerId: null, cancellationToken);

        var customerIds = accumulated.Keys.Union(adjusted.Keys).ToList();
        if (customerIds.Count == 0)
        {
            return [];
        }

        // Removed customers are left out (the query filter hides them).
        var names = await db.Customers.AsNoTracking()
            .Where(c => customerIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name })
            .ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        return customerIds
            .Where(names.ContainsKey)
            .Select(id =>
            {
                var total = accumulated.GetValueOrDefault(id);
                var earned = program.PointsFor(total);
                var manual = adjusted.GetValueOrDefault(id);
                return new LoyaltyStandingDto(id, names[id], total, earned, manual, earned + manual);
            })
            .Where(s => s.Accumulated > 0 || s.AdjustedPoints != 0)
            .OrderByDescending(s => s.Balance)
            .ThenByDescending(s => s.Accumulated)
            .ThenBy(s => s.CustomerName)
            .ToList();
    }
}

/// <summary>The latest manual entries of a program (credits and redemptions), newest first.</summary>
public sealed record GetLoyaltyAdjustmentsQuery(Guid ProgramId) : IQuery<IReadOnlyList<LoyaltyAdjustmentDto>>;

internal sealed class GetLoyaltyAdjustmentsQueryHandler(IApplicationDbContext db, ICurrentUser currentUser)
    : IQueryHandler<GetLoyaltyAdjustmentsQuery, IReadOnlyList<LoyaltyAdjustmentDto>>
{
    private const int Limit = 200;

    public async Task<IReadOnlyList<LoyaltyAdjustmentDto>> Handle(GetLoyaltyAdjustmentsQuery query, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var program = await LoyaltyRules.FindAsync(db, query.ProgramId, cancellationToken);

        return await (
                from adjustment in db.LoyaltyAdjustments.AsNoTracking()
                join customer in db.Customers.AsNoTracking() on adjustment.CustomerId equals customer.Id
                where adjustment.ProgramId == program.Id
                orderby adjustment.CreatedAt descending
                select new LoyaltyAdjustmentDto(
                    adjustment.Id,
                    adjustment.CustomerId,
                    customer.Name,
                    adjustment.Points,
                    adjustment.Reason,
                    adjustment.CreatedAt,
                    adjustment.CreatedBy))
            .Take(Limit)
            .ToListAsync(cancellationToken);
    }
}

// ---------------------------------------------------------------- Commands (admin)

public sealed class SaveLoyaltyProgramRequestValidator : AbstractValidator<SaveLoyaltyProgramRequest>
{
    public SaveLoyaltyProgramRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithName("Nome").MaximumLength(LoyaltyProgram.NameMaxLength);
        RuleFor(x => x.Description).MaximumLength(LoyaltyProgram.DescriptionMaxLength);
        RuleFor(x => x.RuleType).IsInEnum().WithMessage("Escolha como o cliente ganha pontos.");
        RuleFor(x => x.Step)
            .GreaterThan(0).WithMessage(x => x.RuleType == LoyaltyRuleType.Spending
                ? "Informe o valor gasto que gera pontos."
                : "Informe a quantidade comprada que gera pontos.")
            .LessThanOrEqualTo(LoyaltyProgram.MaxStep);
        RuleFor(x => x.PointsPerStep).InclusiveBetween(1, LoyaltyProgram.MaxPointsPerStep).WithName("Pontos ganhos");
        RuleFor(x => x.ProductIds)
            .NotEmpty().When(x => x.RuleType == LoyaltyRuleType.ProductQuantity)
            .WithMessage("Selecione pelo menos um produto que conta pontos.");
        RuleFor(x => x.ProductIds.Count)
            .LessThanOrEqualTo(LoyaltyProgram.MaxProducts).OverridePropertyName(nameof(SaveLoyaltyProgramRequest.ProductIds))
            .WithMessage($"Selecione no máximo {LoyaltyProgram.MaxProducts} produtos.");
        RuleFor(x => x.StartsOn).NotNull().WithMessage("Informe o início da vigência.");
        RuleFor(x => x.EndsOn)
            .Must((request, end) => end!.Value.Date >= request.StartsOn!.Value.Date)
            .When(x => x.StartsOn.HasValue && x.EndsOn.HasValue)
            .WithMessage("O fim da vigência deve ser igual ou posterior ao início.");
        RuleFor(x => x.RewardPoints).GreaterThan(0).When(x => x.RewardPoints.HasValue).WithName("Meta de pontos");
        RuleFor(x => x.RewardDescription)
            .NotEmpty().When(x => x.RewardPoints.HasValue).WithMessage("Descreva o prêmio da meta de pontos.")
            .MaximumLength(LoyaltyProgram.RewardDescriptionMaxLength);
        RuleFor(x => x.RewardPoints)
            .NotNull().When(x => !string.IsNullOrWhiteSpace(x.RewardDescription))
            .WithMessage("Informe quantos pontos o prêmio exige.");
    }
}

public sealed record CreateLoyaltyProgramCommand(SaveLoyaltyProgramRequest Request) : ICommand<Guid>;

public sealed class CreateLoyaltyProgramCommandValidator : AbstractValidator<CreateLoyaltyProgramCommand>
{
    public CreateLoyaltyProgramCommandValidator() => RuleFor(x => x.Request).SetValidator(new SaveLoyaltyProgramRequestValidator());
}

internal sealed class CreateLoyaltyProgramCommandHandler(IApplicationDbContext db, ICurrentUser currentUser)
    : ICommandHandler<CreateLoyaltyProgramCommand, Guid>
{
    public async Task<Guid> Handle(CreateLoyaltyProgramCommand command, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var request = command.Request;
        await LoyaltyRules.EnsureProductsExistAsync(db, request, cancellationToken);

        var program = LoyaltyProgram.Create(
            request.Name,
            request.Description,
            request.RuleType,
            request.Step,
            request.PointsPerStep,
            request.ProductIds,
            DateOnly.FromDateTime(request.StartsOn!.Value),
            request.EndsOn is { } end ? DateOnly.FromDateTime(end) : null,
            request.IsActive,
            request.RewardPoints,
            request.RewardDescription);

        db.LoyaltyPrograms.Add(program);
        await db.SaveChangesAsync(cancellationToken);
        return program.Id;
    }
}

public sealed record UpdateLoyaltyProgramCommand(Guid Id, SaveLoyaltyProgramRequest Request) : ICommand;

public sealed class UpdateLoyaltyProgramCommandValidator : AbstractValidator<UpdateLoyaltyProgramCommand>
{
    public UpdateLoyaltyProgramCommandValidator() => RuleFor(x => x.Request).SetValidator(new SaveLoyaltyProgramRequestValidator());
}

internal sealed class UpdateLoyaltyProgramCommandHandler(IApplicationDbContext db, ICurrentUser currentUser)
    : ICommandHandler<UpdateLoyaltyProgramCommand>
{
    public async Task<Unit> Handle(UpdateLoyaltyProgramCommand command, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var program = await db.LoyaltyPrograms.FirstOrDefaultAsync(p => p.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Programa de pontos", command.Id);

        var request = command.Request;
        await LoyaltyRules.EnsureProductsExistAsync(db, request, cancellationToken);

        program.Update(
            request.Name,
            request.Description,
            request.RuleType,
            request.Step,
            request.PointsPerStep,
            request.ProductIds,
            DateOnly.FromDateTime(request.StartsOn!.Value),
            request.EndsOn is { } end ? DateOnly.FromDateTime(end) : null,
            request.IsActive,
            request.RewardPoints,
            request.RewardDescription);

        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>Removes a program (soft delete: its manual entries stay in the database for the record).</summary>
public sealed record DeleteLoyaltyProgramCommand(Guid Id) : ICommand;

internal sealed class DeleteLoyaltyProgramCommandHandler(IApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : ICommandHandler<DeleteLoyaltyProgramCommand>
{
    public async Task<Unit> Handle(DeleteLoyaltyProgramCommand command, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var program = await db.LoyaltyPrograms.FirstOrDefaultAsync(p => p.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("Programa de pontos", command.Id);

        program.MarkDeleted(clock.GetUtcNow().UtcDateTime, currentUser.AuditName());
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

/// <summary>A manual entry: credit points (positive) or redeem/correct them (negative, never below zero).</summary>
public sealed record AdjustLoyaltyPointsCommand(Guid ProgramId, AdjustLoyaltyPointsRequest Request) : ICommand;

public sealed class AdjustLoyaltyPointsCommandValidator : AbstractValidator<AdjustLoyaltyPointsCommand>
{
    public AdjustLoyaltyPointsCommandValidator()
    {
        RuleFor(x => x.Request.CustomerId).NotEmpty().WithMessage("Selecione o cliente.");
        RuleFor(x => x.Request.Points)
            .NotEqual(0).WithMessage("Informe quantos pontos lançar.")
            .InclusiveBetween(-1_000_000, 1_000_000).WithName("Pontos");
        RuleFor(x => x.Request.Reason).NotEmpty().WithName("Motivo").MaximumLength(LoyaltyAdjustment.ReasonMaxLength);
    }
}

internal sealed class AdjustLoyaltyPointsCommandHandler(IApplicationDbContext db, ICurrentTenant currentTenant, ICurrentUser currentUser)
    : ICommandHandler<AdjustLoyaltyPointsCommand>
{
    public async Task<Unit> Handle(AdjustLoyaltyPointsCommand command, CancellationToken cancellationToken)
    {
        LoyaltyAccess.EnsureAdmin(currentUser);

        var program = await LoyaltyRules.FindAsync(db, command.ProgramId, cancellationToken);
        var customerId = command.Request.CustomerId!.Value;
        if (!await db.Customers.AnyAsync(c => c.Id == customerId, cancellationToken))
        {
            throw new NotFoundException("Cliente", customerId);
        }

        var zone = await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken);
        var balance = await LoyaltyLedger.BalanceAsync(db, program, zone, customerId, cancellationToken);

        db.LoyaltyAdjustments.Add(LoyaltyAdjustment.Create(program, customerId, command.Request.Points, balance, command.Request.Reason));
        await db.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

// ---------------------------------------------------------------- Own score (customer)

/// <summary>The programs running today (active and inside their window) with the signed-in customer's score.</summary>
public sealed record GetMyLoyaltyQuery : IQuery<IReadOnlyList<MyLoyaltyProgramDto>>;

internal sealed class GetMyLoyaltyQueryHandler(
    IApplicationDbContext db,
    ICurrentTenant currentTenant,
    ICurrentUser currentUser,
    TimeProvider clock)
    : IQueryHandler<GetMyLoyaltyQuery, IReadOnlyList<MyLoyaltyProgramDto>>
{
    public async Task<IReadOnlyList<MyLoyaltyProgramDto>> Handle(GetMyLoyaltyQuery query, CancellationToken cancellationToken)
    {
        var customer = await CustomerRules.GetForUserAsync(db, currentUser.RequiredUserId(), tracking: false, cancellationToken);
        var (zone, today) = await LoyaltyLedger.CalendarAsync(db, currentTenant, clock, cancellationToken);

        var programs = await db.LoyaltyPrograms.AsNoTracking()
            .Where(p => p.IsActive && p.StartsOn <= today && (p.EndsOn == null || p.EndsOn >= today))
            .OrderBy(p => p.StartsOn).ThenBy(p => p.Name)
            .ToListAsync(cancellationToken);

        if (programs.Count == 0)
        {
            return [];
        }

        // Customers only see products they can still buy.
        var products = await LoyaltyLedger.ProductNamesAsync(db, programs.SelectMany(p => p.ProductIds), onlyActive: true, cancellationToken);

        var result = new List<MyLoyaltyProgramDto>(programs.Count);
        foreach (var program in programs)
        {
            var accumulated = (await LoyaltyLedger.AccumulatedAsync(db, program, zone, customer.Id, cancellationToken))
                .GetValueOrDefault(customer.Id);
            var adjusted = (await LoyaltyLedger.AdjustmentsAsync(db, program.Id, customer.Id, cancellationToken))
                .GetValueOrDefault(customer.Id);

            result.Add(new MyLoyaltyProgramDto
            {
                ProgramId = program.Id,
                Name = program.Name,
                Description = program.Description,
                RuleType = program.RuleType,
                Step = program.Step,
                PointsPerStep = program.PointsPerStep,
                Products = program.ProductIds.Where(products.ContainsKey).Select(id => products[id]).Order().ToList(),
                StartsOn = program.StartsOn,
                EndsOn = program.EndsOn,
                RewardPoints = program.RewardPoints,
                RewardDescription = program.RewardDescription,
                Accumulated = accumulated,
                Points = Math.Max(0, program.PointsFor(accumulated) + adjusted),
                RemainingForNextPoints = program.RemainingForNextPoints(accumulated)
            });
        }

        return result;
    }
}

// ---------------------------------------------------------------- Shared helpers

internal static class LoyaltyAccess
{
    /// <summary>Managers are staff too, but loyalty programs belong to the admin.</summary>
    public static void EnsureAdmin(ICurrentUser user)
    {
        if (!user.IsAdmin())
        {
            throw new ForbiddenAccessException("Somente administradores podem gerenciar os programas de pontos.");
        }
    }
}

internal static class LoyaltyRules
{
    public static async Task<LoyaltyProgram> FindAsync(IApplicationDbContext db, Guid id, CancellationToken cancellationToken) =>
        await db.LoyaltyPrograms.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
        ?? throw new NotFoundException("Programa de pontos", id);

    public static async Task EnsureProductsExistAsync(IApplicationDbContext db, SaveLoyaltyProgramRequest request, CancellationToken cancellationToken)
    {
        if (request.RuleType != LoyaltyRuleType.ProductQuantity)
        {
            return;
        }

        var ids = request.ProductIds.Where(id => id != Guid.Empty).Distinct().ToList();
        var found = await db.Products.CountAsync(p => ids.Contains(p.Id), cancellationToken);
        if (found != ids.Count)
        {
            throw new RequestValidationException(nameof(SaveLoyaltyProgramRequest.ProductIds), "Um ou mais produtos não foram encontrados.");
        }
    }
}

/// <summary>Works out scores from the orders (see the notes at the top of the file).</summary>
internal static class LoyaltyLedger
{
    /// <summary>The tenant's time zone and local date (programs run on calendar days).</summary>
    public static async Task<(TimeZoneInfo Zone, DateOnly Today)> CalendarAsync(
        IApplicationDbContext db,
        ICurrentTenant currentTenant,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var zone = await TenantTime.GetZoneAsync(db, currentTenant, cancellationToken);
        return (zone, TenantTime.Today(clock.GetUtcNow().UtcDateTime, zone));
    }

    /// <summary>UTC bounds of the validity window: [start of the first day, start of the day after the last).</summary>
    public static (DateTime FromUtc, DateTime? ToUtc) WindowUtc(LoyaltyProgram program, TimeZoneInfo zone) =>
        (TenantTime.StartOfDayUtc(program.StartsOn.ToDateTime(TimeOnly.MinValue), zone),
         program.EndsOn is { } end ? TenantTime.EndOfDayUtc(end.ToDateTime(TimeOnly.MinValue), zone) : null);

    /// <summary>
    /// R$ spent (products minus discount, without the delivery fee) or quantity bought of the program's products,
    /// per customer, over the delivered orders placed inside the window.
    /// </summary>
    public static async Task<Dictionary<Guid, decimal>> AccumulatedAsync(
        IApplicationDbContext db,
        LoyaltyProgram program,
        TimeZoneInfo zone,
        Guid? customerId,
        CancellationToken cancellationToken)
    {
        var (fromUtc, toUtc) = WindowUtc(program, zone);
        var orders = db.Orders.AsNoTracking().Where(o => o.Status == OrderStatus.Delivered && o.PlacedAt >= fromUtc);
        if (toUtc is { } end)
        {
            orders = orders.Where(o => o.PlacedAt < end);
        }

        if (customerId is { } id)
        {
            orders = orders.Where(o => o.CustomerId == id);
        }

        if (program.RuleType == LoyaltyRuleType.Spending)
        {
            return await orders
                .GroupBy(o => o.CustomerId)
                .Select(g => new { CustomerId = g.Key, Total = g.Sum(o => o.Subtotal > o.Discount ? o.Subtotal - o.Discount : 0m) })
                .ToDictionaryAsync(x => x.CustomerId, x => x.Total, cancellationToken);
        }

        var productIds = program.ProductIds.ToList();
        if (productIds.Count == 0)
        {
            return [];
        }

        return await (
                from order in orders
                from item in order.Items
                where productIds.Contains(item.ProductId)
                group new { order.CustomerId, item.Quantity } by order.CustomerId into g
                select new { CustomerId = g.Key, Total = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.CustomerId, x => x.Total, cancellationToken);
    }

    /// <summary>Sum of the manual entries per customer.</summary>
    public static async Task<Dictionary<Guid, int>> AdjustmentsAsync(
        IApplicationDbContext db,
        Guid programId,
        Guid? customerId,
        CancellationToken cancellationToken)
    {
        var adjustments = db.LoyaltyAdjustments.AsNoTracking().Where(a => a.ProgramId == programId);
        if (customerId is { } id)
        {
            adjustments = adjustments.Where(a => a.CustomerId == id);
        }

        return await adjustments
            .GroupBy(a => a.CustomerId)
            .Select(g => new { CustomerId = g.Key, Points = g.Sum(a => a.Points) })
            .ToDictionaryAsync(x => x.CustomerId, x => x.Points, cancellationToken);
    }

    /// <summary>A customer's current points: earned from orders plus manual entries.</summary>
    public static async Task<int> BalanceAsync(
        IApplicationDbContext db,
        LoyaltyProgram program,
        TimeZoneInfo zone,
        Guid customerId,
        CancellationToken cancellationToken)
    {
        var accumulated = (await AccumulatedAsync(db, program, zone, customerId, cancellationToken)).GetValueOrDefault(customerId);
        var adjusted = (await AdjustmentsAsync(db, program.Id, customerId, cancellationToken)).GetValueOrDefault(customerId);
        return program.PointsFor(accumulated) + adjusted;
    }

    public static async Task<Dictionary<Guid, string>> ProductNamesAsync(
        IApplicationDbContext db,
        IEnumerable<Guid> productIds,
        bool onlyActive,
        CancellationToken cancellationToken)
    {
        var ids = productIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await db.Products.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .WhereIf(onlyActive, p => p.IsActive)
            .Select(p => new { p.Id, p.Name })
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken);
    }
}

internal static class LoyaltyMapper
{
    public static LoyaltyProgramDto ToDto(LoyaltyProgram program, DateOnly today, IReadOnlyDictionary<Guid, string> productNames) => new()
    {
        Id = program.Id,
        Name = program.Name,
        Description = program.Description,
        RuleType = program.RuleType,
        Step = program.Step,
        PointsPerStep = program.PointsPerStep,
        Products = program.ProductIds
            .Where(productNames.ContainsKey)
            .Select(id => new LookupDto(id, productNames[id]))
            .OrderBy(p => p.Name)
            .ToList(),
        StartsOn = program.StartsOn,
        EndsOn = program.EndsOn,
        IsActive = program.IsActive,
        RewardPoints = program.RewardPoints,
        RewardDescription = program.RewardDescription,
        Status = program.StatusOn(today),
        CreatedAt = program.CreatedAt
    };
}
