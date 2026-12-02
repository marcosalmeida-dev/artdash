using ArtDash.Application.Features.Loyalty;
using ArtDash.Shared.Contracts.Loyalty;
using ArtDash.Shared.Enums;

namespace ArtDash.Application.Tests;

public sealed class LoyaltyValidationTests
{
    private static readonly SaveLoyaltyProgramRequestValidator Validator = new();

    [Fact]
    public void A_complete_spending_program_is_valid()
    {
        var result = Validator.Validate(Spending());

        result.IsValid.ShouldBeTrue(string.Join("; ", result.Errors.Select(e => e.ErrorMessage)));
    }

    [Fact]
    public void A_quantity_program_needs_products()
    {
        var request = Spending();
        request.RuleType = LoyaltyRuleType.ProductQuantity;

        Validator.Validate(request).Errors.ShouldContain(e => e.PropertyName == nameof(SaveLoyaltyProgramRequest.ProductIds));

        request.ProductIds = [Guid.NewGuid()];
        Validator.Validate(request).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void The_window_needs_a_start_and_cannot_end_before_it()
    {
        var request = Spending();
        request.StartsOn = null;
        Validator.Validate(request).Errors.ShouldContain(e => e.PropertyName == nameof(SaveLoyaltyProgramRequest.StartsOn));

        request = Spending();
        request.EndsOn = request.StartsOn!.Value.AddDays(-1);
        Validator.Validate(request).Errors.ShouldContain(e => e.PropertyName == nameof(SaveLoyaltyProgramRequest.EndsOn));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(10, 0)]
    public void Step_and_points_must_be_positive(decimal step, int points)
    {
        var request = Spending();
        request.Step = step;
        request.PointsPerStep = points;

        Validator.Validate(request).IsValid.ShouldBeFalse();
    }

    [Fact]
    public void A_reward_needs_both_the_goal_and_the_description()
    {
        var request = Spending();
        request.RewardPoints = 100;
        Validator.Validate(request).Errors.ShouldContain(e => e.PropertyName == nameof(SaveLoyaltyProgramRequest.RewardDescription));

        request.RewardPoints = null;
        request.RewardDescription = "Brinde";
        Validator.Validate(request).Errors.ShouldContain(e => e.PropertyName == nameof(SaveLoyaltyProgramRequest.RewardPoints));
    }

    private static SaveLoyaltyProgramRequest Spending() => new()
    {
        Name = "Clube de pontos",
        RuleType = LoyaltyRuleType.Spending,
        Step = 10m,
        PointsPerStep = 1,
        StartsOn = new DateTime(2026, 12, 1),
        EndsOn = new DateTime(2026, 12, 31)
    };
}
