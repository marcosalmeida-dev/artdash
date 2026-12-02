namespace ArtDash.Domain.Loyalty;

/// <summary>
/// A points program of the store. Customers earn <see cref="PointsPerStep"/> points for every full
/// <see cref="Step"/> they accumulate inside the validity window:
/// <list type="bullet">
///   <item><see cref="LoyaltyRuleType.Spending"/>: R$ spent on products (delivery fee left out, discounts taken off);</item>
///   <item><see cref="LoyaltyRuleType.ProductQuantity"/>: quantity bought of the products in <see cref="ProductIds"/>.</item>
/// </list>
/// The score is not stored: it is worked out from the customer's delivered orders placed between
/// <see cref="StartsOn"/> and <see cref="EndsOn"/> (tenant's calendar), so editing the rule or the window recounts
/// everyone. Manual credits and redemptions are <see cref="LoyaltyAdjustment"/> rows.
/// </summary>
public sealed class LoyaltyProgram : BaseSoftDeleteTenantEntity
{
    public const int NameMaxLength = 100;
    public const int DescriptionMaxLength = 1000;
    public const int RewardDescriptionMaxLength = 200;
    public const int MaxProducts = 200;
    public const int MaxPointsPerStep = 100_000;
    public const decimal MaxStep = 1_000_000m;

    private LoyaltyProgram()
    {
    }

    public string Name { get; private set; } = string.Empty;
    public string? Description { get; private set; }
    public LoyaltyRuleType RuleType { get; private set; }

    /// <summary>"Every X": R$ (spending, 2 decimals) or a quantity in each product's unit of sale (3 decimals).</summary>
    public decimal Step { get; private set; }

    public int PointsPerStep { get; private set; }

    /// <summary>Products that count in a quantity program (empty for spending programs).</summary>
    public List<Guid> ProductIds { get; private set; } = [];

    /// <summary>First day of the window: orders placed from this day on count.</summary>
    public DateOnly StartsOn { get; private set; }

    /// <summary>Last day of the window, inclusive. Null: open-ended.</summary>
    public DateOnly? EndsOn { get; private set; }

    /// <summary>Paused programs are hidden from customers but keep their history.</summary>
    public bool IsActive { get; private set; } = true;

    /// <summary>Optional goal: points needed for the reward described in <see cref="RewardDescription"/>.</summary>
    public int? RewardPoints { get; private set; }

    public string? RewardDescription { get; private set; }

    public static LoyaltyProgram Create(
        string name,
        string? description,
        LoyaltyRuleType ruleType,
        decimal step,
        int pointsPerStep,
        IEnumerable<Guid>? productIds,
        DateOnly startsOn,
        DateOnly? endsOn,
        bool isActive,
        int? rewardPoints,
        string? rewardDescription)
    {
        var program = new LoyaltyProgram();
        program.Update(name, description, ruleType, step, pointsPerStep, productIds, startsOn, endsOn, isActive, rewardPoints, rewardDescription);
        return program;
    }

    /// <summary>Replaces the whole configuration. Invalid values are rejected with a message for the admin.</summary>
    public void Update(
        string name,
        string? description,
        LoyaltyRuleType ruleType,
        decimal step,
        int pointsPerStep,
        IEnumerable<Guid>? productIds,
        DateOnly startsOn,
        DateOnly? endsOn,
        bool isActive,
        int? rewardPoints,
        string? rewardDescription)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (trimmedName.Length == 0)
        {
            throw new DomainException("Informe o nome do programa de pontos.");
        }

        if (trimmedName.Length > NameMaxLength)
        {
            throw new DomainException($"O nome do programa pode ter no máximo {NameMaxLength} caracteres.");
        }

        if (!Enum.IsDefined(ruleType))
        {
            throw new DomainException("Escolha como o cliente ganha pontos.");
        }

        var roundedStep = decimal.Round(step, ruleType == LoyaltyRuleType.Spending ? 2 : 3);
        if (roundedStep <= 0 || roundedStep > MaxStep)
        {
            throw new DomainException(ruleType == LoyaltyRuleType.Spending
                ? "Informe o valor gasto que gera pontos (maior que zero)."
                : "Informe a quantidade comprada que gera pontos (maior que zero).");
        }

        if (pointsPerStep is < 1 or > MaxPointsPerStep)
        {
            throw new DomainException($"Os pontos ganhos devem estar entre 1 e {MaxPointsPerStep:N0}.");
        }

        var products = ruleType == LoyaltyRuleType.ProductQuantity
            ? (productIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList()
            : [];

        if (ruleType == LoyaltyRuleType.ProductQuantity && products.Count == 0)
        {
            throw new DomainException("Selecione pelo menos um produto que conta pontos.");
        }

        if (products.Count > MaxProducts)
        {
            throw new DomainException($"Selecione no máximo {MaxProducts} produtos.");
        }

        if (endsOn is { } end && end < startsOn)
        {
            throw new DomainException("O fim da vigência deve ser igual ou posterior ao início.");
        }

        var reward = rewardDescription?.Trim();
        if (rewardPoints is not null && rewardPoints <= 0)
        {
            throw new DomainException("A meta de pontos do prêmio deve ser maior que zero.");
        }

        if (rewardPoints is not null && string.IsNullOrEmpty(reward))
        {
            throw new DomainException("Descreva o prêmio da meta de pontos.");
        }

        if (rewardPoints is null && !string.IsNullOrEmpty(reward))
        {
            throw new DomainException("Informe quantos pontos o prêmio exige.");
        }

        if (reward?.Length > RewardDescriptionMaxLength)
        {
            throw new DomainException($"A descrição do prêmio pode ter no máximo {RewardDescriptionMaxLength} caracteres.");
        }

        Name = trimmedName;
        Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        RuleType = ruleType;
        Step = roundedStep;
        PointsPerStep = pointsPerStep;
        ProductIds = products;
        StartsOn = startsOn;
        EndsOn = endsOn;
        IsActive = isActive;
        RewardPoints = rewardPoints;
        RewardDescription = string.IsNullOrEmpty(reward) ? null : reward;
    }

    /// <summary>Where the program stands on <paramref name="today"/> (the tenant's local date).</summary>
    public LoyaltyProgramStatus StatusOn(DateOnly today) =>
        !IsActive ? LoyaltyProgramStatus.Paused
        : today < StartsOn ? LoyaltyProgramStatus.Scheduled
        : EndsOn is { } end && today > end ? LoyaltyProgramStatus.Ended
        : LoyaltyProgramStatus.Active;

    /// <summary>Points for an accumulated amount or quantity: whole steps only (R$ 95 at R$ 10 a point is 9 points).</summary>
    public int PointsFor(decimal accumulated)
    {
        if (accumulated <= 0 || Step <= 0)
        {
            return 0;
        }

        var points = decimal.Floor(accumulated / Step) * PointsPerStep;
        return points >= int.MaxValue ? int.MaxValue : (int)points;
    }

    /// <summary>What is still missing (R$ or quantity) for the next <see cref="PointsPerStep"/> points.</summary>
    public decimal RemainingForNextPoints(decimal accumulated)
    {
        if (Step <= 0)
        {
            return 0m;
        }

        if (accumulated <= 0)
        {
            return Step;
        }

        return Step - accumulated % Step;
    }
}

/// <summary>
/// A manual entry in a customer's score: a credit (positive) or a redemption/correction (negative). The audit
/// fields record when and by whom.
/// </summary>
public sealed class LoyaltyAdjustment : BaseTenantEntity
{
    public const int ReasonMaxLength = 300;

    private LoyaltyAdjustment()
    {
    }

    public Guid ProgramId { get; private set; }
    public Guid CustomerId { get; private set; }
    public int Points { get; private set; }
    public string Reason { get; private set; } = string.Empty;

    /// <summary>
    /// Records <paramref name="points"/> for the customer. A debit may not take the balance below zero: points
    /// that were never earned cannot be redeemed.
    /// </summary>
    public static LoyaltyAdjustment Create(LoyaltyProgram program, Guid customerId, int points, int currentBalance, string reason)
    {
        ArgumentNullException.ThrowIfNull(program);

        if (customerId == Guid.Empty)
        {
            throw new DomainException("Selecione o cliente.");
        }

        if (points == 0)
        {
            throw new DomainException("Informe quantos pontos lançar.");
        }

        var trimmed = reason?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new DomainException("Informe o motivo do lançamento (ex.: troca por prêmio, correção).");
        }

        if (trimmed.Length > ReasonMaxLength)
        {
            throw new DomainException($"O motivo pode ter no máximo {ReasonMaxLength} caracteres.");
        }

        if (points < 0 && (long)currentBalance + points < 0)
        {
            throw new DomainException(
                $"O cliente tem {Math.Max(0, currentBalance):N0} pontos neste programa: não é possível debitar {-(long)points:N0}.");
        }

        return new LoyaltyAdjustment
        {
            ProgramId = program.Id,
            CustomerId = customerId,
            Points = points,
            Reason = trimmed
        };
    }
}
