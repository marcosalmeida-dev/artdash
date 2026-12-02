using ArtDash.Shared.Contracts.Common;
using ArtDash.Shared.Enums;

namespace ArtDash.Shared.Contracts.Loyalty;

/// <summary>A loyalty program as the admin manages it.</summary>
public sealed record LoyaltyProgramDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public LoyaltyRuleType RuleType { get; init; }

    /// <summary>"Every X": an amount in R$ (spending) or a quantity of the program's products.</summary>
    public decimal Step { get; init; }

    /// <summary>Points earned for each full <see cref="Step"/>.</summary>
    public int PointsPerStep { get; init; }

    /// <summary>The products that count (quantity programs only).</summary>
    public IReadOnlyList<LookupDto> Products { get; init; } = [];

    /// <summary>First day of the validity window (tenant's calendar).</summary>
    public DateOnly StartsOn { get; init; }

    /// <summary>Last day of the validity window, inclusive. Null: no end date.</summary>
    public DateOnly? EndsOn { get; init; }

    public bool IsActive { get; init; }

    /// <summary>Optional goal shown to customers: how many points the reward takes...</summary>
    public int? RewardPoints { get; init; }

    /// <summary>...and what it is ("Um fardo de água grátis").</summary>
    public string? RewardDescription { get; init; }

    public LoyaltyProgramStatus Status { get; init; }
    public DateTime CreatedAt { get; init; }
}

public sealed class SaveLoyaltyProgramRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public LoyaltyRuleType RuleType { get; set; } = LoyaltyRuleType.Spending;
    public decimal Step { get; set; }
    public int PointsPerStep { get; set; } = 1;

    /// <summary>Required for quantity programs; ignored for spending programs.</summary>
    public List<Guid> ProductIds { get; set; } = [];

    /// <summary>Calendar date (the time part is ignored).</summary>
    public DateTime? StartsOn { get; set; }

    /// <summary>Calendar date, inclusive (the time part is ignored). Null: no end date.</summary>
    public DateTime? EndsOn { get; set; }

    public bool IsActive { get; set; } = true;
    public int? RewardPoints { get; set; }
    public string? RewardDescription { get; set; }

    public static SaveLoyaltyProgramRequest From(LoyaltyProgramDto dto) => new()
    {
        Name = dto.Name,
        Description = dto.Description,
        RuleType = dto.RuleType,
        Step = dto.Step,
        PointsPerStep = dto.PointsPerStep,
        ProductIds = dto.Products.Select(p => p.Id).ToList(),
        StartsOn = dto.StartsOn.ToDateTime(TimeOnly.MinValue),
        EndsOn = dto.EndsOn?.ToDateTime(TimeOnly.MinValue),
        IsActive = dto.IsActive,
        RewardPoints = dto.RewardPoints,
        RewardDescription = dto.RewardDescription
    };
}

/// <summary>A customer's score in one program.</summary>
/// <param name="Accumulated">What counted so far: R$ spent (spending) or quantity bought (quantity programs).</param>
/// <param name="EarnedPoints">Points from delivered orders placed inside the validity window.</param>
/// <param name="AdjustedPoints">Sum of the manual entries (credits and redemptions).</param>
/// <param name="Balance">Earned plus adjusted: the customer's current points.</param>
public sealed record LoyaltyStandingDto(
    Guid CustomerId,
    string CustomerName,
    decimal Accumulated,
    int EarnedPoints,
    int AdjustedPoints,
    int Balance);

/// <summary>A manual entry: a credit (positive) or a redemption/correction (negative).</summary>
public sealed record LoyaltyAdjustmentDto(
    Guid Id,
    Guid CustomerId,
    string CustomerName,
    int Points,
    string Reason,
    DateTime CreatedAt,
    string? CreatedBy);

public sealed class AdjustLoyaltyPointsRequest
{
    public Guid? CustomerId { get; set; }

    /// <summary>Positive credits points; negative takes them off (redeeming a reward, fixing a mistake).</summary>
    public int Points { get; set; }

    public string Reason { get; set; } = string.Empty;
}

/// <summary>An active program as the signed-in customer sees it, with their current score.</summary>
public sealed record MyLoyaltyProgramDto
{
    public Guid ProgramId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Description { get; init; }
    public LoyaltyRuleType RuleType { get; init; }
    public decimal Step { get; init; }
    public int PointsPerStep { get; init; }

    /// <summary>Names of the products that count (quantity programs).</summary>
    public IReadOnlyList<string> Products { get; init; } = [];

    public DateOnly StartsOn { get; init; }
    public DateOnly? EndsOn { get; init; }
    public int? RewardPoints { get; init; }
    public string? RewardDescription { get; init; }

    /// <summary>R$ spent or quantity bought inside the validity window (delivered orders).</summary>
    public decimal Accumulated { get; init; }

    /// <summary>Current points (earned plus manual entries).</summary>
    public int Points { get; init; }

    /// <summary>What is still missing (R$ or quantity) for the next <see cref="PointsPerStep"/> points.</summary>
    public decimal RemainingForNextPoints { get; init; }
}
