using ArtDash.Domain.Loyalty;

namespace ArtDash.Domain.Tests;

public sealed class LoyaltyProgramTests
{
    private static readonly DateOnly Start = new(2026, 12, 1);
    private static readonly DateOnly End = new(2026, 12, 31);

    [Theory]
    [InlineData(0, 0, 10)]
    [InlineData(9.99, 0, 0.01)]
    [InlineData(10, 2, 10)]
    [InlineData(95, 18, 5)]
    [InlineData(100, 20, 10)]
    public void Spending_earns_points_for_every_full_step(decimal spent, int expectedPoints, decimal expectedRemaining)
    {
        var program = Spending(step: 10m, points: 2);

        program.PointsFor(spent).ShouldBe(expectedPoints);
        program.RemainingForNextPoints(spent).ShouldBe(expectedRemaining);
    }

    [Fact]
    public void A_quantity_program_needs_products_and_keeps_each_one_once()
    {
        var product = Guid.NewGuid();

        Should.Throw<DomainException>(() => Quantity([]));

        var program = Quantity([product, product, Guid.Empty]);
        program.ProductIds.ShouldBe(new[] { product });
        program.PointsFor(13.5m).ShouldBe(10); // two full steps of 6 at 5 points each
        program.RemainingForNextPoints(13.5m).ShouldBe(4.5m);
    }

    [Fact]
    public void A_spending_program_ignores_products()
    {
        var program = LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, 10m, 1, [Guid.NewGuid()], Start, End, true, null, null);

        program.ProductIds.ShouldBeEmpty();
    }

    [Fact]
    public void The_window_cannot_end_before_it_starts()
    {
        Should.Throw<DomainException>(() =>
            LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, 10m, 1, null, Start, Start.AddDays(-1), true, null, null));

        LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, 10m, 1, null, Start, Start, true, null, null)
            .EndsOn.ShouldBe(Start);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(10, 0)]
    public void Step_and_points_must_be_positive(decimal step, int points) =>
        Should.Throw<DomainException>(() =>
            LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, step, points, null, Start, null, true, null, null));

    [Fact]
    public void A_reward_needs_both_the_goal_and_the_description()
    {
        Should.Throw<DomainException>(() =>
            LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, 10m, 1, null, Start, null, true, 100, " "));
        Should.Throw<DomainException>(() =>
            LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, 10m, 1, null, Start, null, true, null, "Brinde"));

        var program = LoyaltyProgram.Create("Clube", null, LoyaltyRuleType.Spending, 10m, 1, null, Start, null, true, 100, " Brinde ");
        program.RewardPoints.ShouldBe(100);
        program.RewardDescription.ShouldBe("Brinde");
    }

    [Fact]
    public void The_status_follows_the_window_inclusively_and_the_active_switch()
    {
        var program = Spending();

        program.StatusOn(Start.AddDays(-1)).ShouldBe(LoyaltyProgramStatus.Scheduled);
        program.StatusOn(Start).ShouldBe(LoyaltyProgramStatus.Active);
        program.StatusOn(End).ShouldBe(LoyaltyProgramStatus.Active);
        program.StatusOn(End.AddDays(1)).ShouldBe(LoyaltyProgramStatus.Ended);

        program.Update(program.Name, null, program.RuleType, program.Step, program.PointsPerStep, null, Start, null, false, null, null);
        program.StatusOn(Start).ShouldBe(LoyaltyProgramStatus.Paused);
    }

    [Fact]
    public void A_debit_cannot_take_the_balance_below_zero()
    {
        var program = Spending();
        var customer = Guid.NewGuid();

        Should.Throw<DomainException>(() => LoyaltyAdjustment.Create(program, customer, -11, 10, "Troca"));

        var debit = LoyaltyAdjustment.Create(program, customer, -10, 10, " Troca por brinde ");
        debit.Points.ShouldBe(-10);
        debit.Reason.ShouldBe("Troca por brinde");
        debit.ProgramId.ShouldBe(program.Id);
    }

    [Fact]
    public void An_entry_needs_points_a_customer_and_a_reason()
    {
        var program = Spending();

        Should.Throw<DomainException>(() => LoyaltyAdjustment.Create(program, Guid.NewGuid(), 0, 0, "Bônus"));
        Should.Throw<DomainException>(() => LoyaltyAdjustment.Create(program, Guid.Empty, 5, 0, "Bônus"));
        Should.Throw<DomainException>(() => LoyaltyAdjustment.Create(program, Guid.NewGuid(), 5, 0, "  "));
        LoyaltyAdjustment.Create(program, Guid.NewGuid(), 5, 0, "Bônus").Points.ShouldBe(5);
    }

    private static LoyaltyProgram Spending(decimal step = 10m, int points = 1) =>
        LoyaltyProgram.Create("Clube de pontos", "Ganhe pontos", LoyaltyRuleType.Spending, step, points, null, Start, End, true, null, null);

    private static LoyaltyProgram Quantity(IEnumerable<Guid> products) =>
        LoyaltyProgram.Create("Compre e ganhe", null, LoyaltyRuleType.ProductQuantity, 6m, 5, products, Start, End, true, null, null);
}
