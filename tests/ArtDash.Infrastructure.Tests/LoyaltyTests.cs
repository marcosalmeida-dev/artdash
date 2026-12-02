using ArtDash.Application.Common.Exceptions;
using ArtDash.Application.Common.Interfaces;
using ArtDash.Application.Features.Loyalty;
using ArtDash.Domain.Common;
using ArtDash.Domain.Customers;
using ArtDash.Domain.Loyalty;
using ArtDash.Domain.Orders;
using ArtDash.Domain.Tenants;
using ArtDash.Infrastructure.MultiTenancy;
using ArtDash.Infrastructure.Persistence;
using ArtDash.Infrastructure.Persistence.Interceptors;
using ArtDash.Shared.Constants;
using ArtDash.Shared.Contracts.Loyalty;
using ArtDash.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace ArtDash.Infrastructure.Tests;

/// <summary>Scores worked out from the orders, through the real handlers (tenant in America/Sao_Paulo, UTC-3).</summary>
public sealed class LoyaltyTests
{
    private static readonly DateOnly Start = new(2026, 10, 20);
    private static readonly DateOnly End = new(2026, 10, 22);

    [Fact]
    public void The_sql_server_model_has_the_loyalty_tables()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelValidation;Integrated Security=True;TrustServerCertificate=True")
            .Options;
        using var db = new ApplicationDbContext(options, new CurrentTenant());

        var script = db.Database.GenerateCreateScript();

        script.ShouldContain("CREATE TABLE [LoyaltyPrograms]");
        script.ShouldContain("CREATE TABLE [LoyaltyAdjustments]");
        script.ShouldContain("[ProductIds] nvarchar(max) NOT NULL");
    }

    [Fact]
    public async Task Spending_adds_up_delivered_orders_placed_inside_the_local_window()
    {
        await using var fixture = new Fixture();
        var ana = fixture.Customer("Ana");
        Fixture.Deliver(fixture.Order(ana, Utc(20, 3), 55m));                 // 20th, 00:00 local: first minute
        var discounted = fixture.Order(ana, Utc(23, 2, 59), 50m);              // 22nd, 23:59 local: last minute
        discounted.SetDeliveryFee(12m);                                       // the fee never counts
        discounted.ApplyDiscount(10m);                                        // the discount does
        Fixture.Deliver(discounted);
        Fixture.Deliver(fixture.Order(ana, Utc(20, 2, 59), 500m));             // 19th local: before the window
        Fixture.Deliver(fixture.Order(ana, Utc(23, 3), 500m));                 // 23rd local: after the window
        fixture.Order(ana, Utc(21, 12), 300m);                                // not delivered yet
        fixture.Order(ana, Utc(21, 13), 300m).Cancel("Desistiu", Utc(21, 14), "test");
        var program = fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 2);
        await fixture.Save();

        var standing = (await fixture.Standings(program)).ShouldHaveSingleItem();

        standing.CustomerId.ShouldBe(ana.Id);
        standing.Accumulated.ShouldBe(95m);
        standing.EarnedPoints.ShouldBe(18);
        standing.AdjustedPoints.ShouldBe(0);
        standing.Balance.ShouldBe(18);
    }

    [Fact]
    public async Task Quantity_counts_only_the_program_products_across_orders()
    {
        await using var fixture = new Fixture();
        var water = Guid.NewGuid();
        var cola = Guid.NewGuid();
        var bruno = fixture.Customer("Bruno");
        var first = fixture.Order(bruno, Utc(20, 12), 18.9m, water, 4m);
        first.AddItem(cola, "Cola", null, UnitOfMeasure.Unit, 9.49m, 10m);
        Fixture.Deliver(first);
        Fixture.Deliver(fixture.Order(bruno, Utc(21, 12), 18.9m, water, 3m));
        var program = fixture.Program(LoyaltyRuleType.ProductQuantity, step: 6m, points: 5, products: [water]);
        await fixture.Save();

        var standing = (await fixture.Standings(program)).ShouldHaveSingleItem();

        standing.Accumulated.ShouldBe(7m);
        standing.EarnedPoints.ShouldBe(5);
    }

    [Fact]
    public async Task Manual_entries_add_to_the_score_and_a_redemption_cannot_exceed_the_balance()
    {
        await using var fixture = new Fixture();
        var ana = fixture.Customer("Ana");
        var bruno = fixture.Customer("Bruno");
        Fixture.Deliver(fixture.Order(ana, Utc(21, 12), 100m));
        var program = fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1);
        await fixture.Save();

        await Should.ThrowAsync<DomainException>(() => fixture.Adjust(program, ana, -11, "Troca"));
        await fixture.Adjust(program, ana, -10, "Troca por brinde");
        await fixture.Adjust(program, bruno, 5, "Bônus de boas-vindas");

        var standings = await fixture.Standings(program);

        standings.Select(s => (s.CustomerName, s.EarnedPoints, s.AdjustedPoints, s.Balance)).ShouldBe(new[]
        {
            ("Bruno", 0, 5, 5),
            ("Ana", 10, -10, 0)
        });
        (await fixture.Adjustments(program)).Select(a => a.Points).ShouldBe(new[] { 5, -10 }, ignoreOrder: true);
    }

    [Fact]
    public async Task Customers_see_only_the_programs_running_today_with_their_own_points()
    {
        await using var fixture = new Fixture();
        var ana = fixture.Customer("Ana", fixture.User.UserId);
        var other = fixture.Customer("Other");
        Fixture.Deliver(fixture.Order(ana, Utc(20, 12), 96m));
        Fixture.Deliver(fixture.Order(other, Utc(20, 12), 1000m));
        var running = fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1, reward: 50);
        fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1, start: End.AddDays(3), end: null);    // scheduled
        fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1, start: Start.AddDays(-30), end: Start.AddDays(-2)); // ended
        fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1, active: false);                       // paused
        await fixture.Save();
        await fixture.Adjust(running, ana, 3, "Bônus");
        fixture.User.Roles = [AppRoles.Customer];

        var mine = (await fixture.MyLoyalty()).ShouldHaveSingleItem();

        mine.ProgramId.ShouldBe(running.Id);
        mine.Accumulated.ShouldBe(96m);
        mine.Points.ShouldBe(12);
        mine.RemainingForNextPoints.ShouldBe(4m);
        mine.RewardPoints.ShouldBe(50);
    }

    [Fact]
    public async Task Only_admins_manage_programs()
    {
        await using var fixture = new Fixture();
        var program = fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1);
        await fixture.Save();
        fixture.User.Roles = [AppRoles.Manager];

        await Should.ThrowAsync<ForbiddenAccessException>(() => fixture.Programs());
        await Should.ThrowAsync<ForbiddenAccessException>(() => fixture.Standings(program));
        await Should.ThrowAsync<ForbiddenAccessException>(() =>
            new CreateLoyaltyProgramCommandHandler(fixture.Db, fixture.User).Handle(
                new CreateLoyaltyProgramCommand(new SaveLoyaltyProgramRequest { Name = "X", Step = 1m, StartsOn = Utc(20, 12) }),
                TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Programs_belong_to_their_tenant()
    {
        await using var fixture = new Fixture();
        var firstTenantId = fixture.Db.CurrentTenantId;
        fixture.Program(LoyaltyRuleType.Spending, step: 10m, points: 1);
        await fixture.Save();
        fixture.Db.ChangeTracker.Clear();

        var second = new Tenant("Second", "second");
        second.Store.TimeZoneId = "America/Sao_Paulo";
        fixture.CurrentTenant.Set(second.Id, second.Slug);
        fixture.Db.Tenants.Add(second);
        await fixture.Save();

        (await fixture.Programs()).ShouldBeEmpty();

        fixture.CurrentTenant.Set(firstTenantId, "loyalty");
        (await fixture.Programs()).ShouldHaveSingleItem().Status.ShouldBe(LoyaltyProgramStatus.Active);
    }

    private static DateTime Utc(int day, int hour, int minute = 0) =>
        new(2026, 10, day, hour, minute, 0, DateTimeKind.Utc);

    private sealed class Fixture : IAsyncDisposable
    {
        // 21/10/2026 12:00 in São Paulo: "today" is the 21st.
        private static readonly DateTimeOffset Now = new(2026, 10, 21, 15, 0, 0, TimeSpan.Zero);
        private readonly TimeProvider _clock = new FixedClock(Now);
        private int _orders;

        public CurrentTenant CurrentTenant { get; } = new();
        public TestUser User { get; } = new();
        public ApplicationDbContext Db { get; }

        public Fixture()
        {
            var tenant = new Tenant("Loyalty", "loyalty");
            tenant.Store.TimeZoneId = "America/Sao_Paulo";
            CurrentTenant.Set(tenant.Id, tenant.Slug);
            var options = new DbContextOptionsBuilder<ApplicationDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableEntityInterceptor(User, CurrentTenant, _clock))
                .Options;
            Db = new ApplicationDbContext(options, CurrentTenant);
            Db.Tenants.Add(tenant);
        }

        public Customer Customer(string name, Guid? userId = null)
        {
            var customer = new Customer { Name = name, UserId = userId };
            Db.Customers.Add(customer);
            return customer;
        }

        public Order Order(Customer customer, DateTime placedAt, decimal unitPrice, Guid? productId = null, decimal quantity = 1m)
        {
            var number = (++_orders).ToString("D6");
            var order = ArtDash.Domain.Orders.Order.Create(number, Guid.NewGuid().ToString("N")[..10], customer, OrderChannel.Backoffice,
                PaymentTiming.OnDelivery, PaymentMethod.Cash, new Address(), null, placedAt, "test");
            order.AddItem(productId ?? Guid.NewGuid(), "Product", null, UnitOfMeasure.Unit, unitPrice, quantity);
            Db.Orders.Add(order);
            return order;
        }

        public static void Deliver(Order order)
        {
            var at = order.PlacedAt.AddHours(1);
            order.Confirm(at, "test");
            order.MarkOutForDelivery(Guid.NewGuid(), at, "test");
            order.MarkDelivered(at, "test", null);
        }

        public LoyaltyProgram Program(
            LoyaltyRuleType rule,
            decimal step,
            int points,
            IEnumerable<Guid>? products = null,
            DateOnly? start = null,
            DateOnly? end = default,
            bool active = true,
            int? reward = null)
        {
            var program = LoyaltyProgram.Create("Clube", null, rule, step, points, products, start ?? Start,
                start is null && end is null ? End : end, active, reward, reward is null ? null : "Brinde");
            Db.LoyaltyPrograms.Add(program);
            return program;
        }

        public Task Save() => Db.SaveChangesAsync(TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<LoyaltyProgramDto>> Programs() =>
            new GetLoyaltyProgramsQueryHandler(Db, CurrentTenant, User, _clock)
                .Handle(new GetLoyaltyProgramsQuery(), TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<LoyaltyStandingDto>> Standings(LoyaltyProgram program) =>
            new GetLoyaltyStandingsQueryHandler(Db, CurrentTenant, User)
                .Handle(new GetLoyaltyStandingsQuery(program.Id), TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<LoyaltyAdjustmentDto>> Adjustments(LoyaltyProgram program) =>
            new GetLoyaltyAdjustmentsQueryHandler(Db, User)
                .Handle(new GetLoyaltyAdjustmentsQuery(program.Id), TestContext.Current.CancellationToken);

        public Task Adjust(LoyaltyProgram program, Customer customer, int points, string reason) =>
            new AdjustLoyaltyPointsCommandHandler(Db, CurrentTenant, User).Handle(
                new AdjustLoyaltyPointsCommand(program.Id, new AdjustLoyaltyPointsRequest { CustomerId = customer.Id, Points = points, Reason = reason }),
                TestContext.Current.CancellationToken);

        public Task<IReadOnlyList<MyLoyaltyProgramDto>> MyLoyalty() =>
            new GetMyLoyaltyQueryHandler(Db, CurrentTenant, User, _clock)
                .Handle(new GetMyLoyaltyQuery(), TestContext.Current.CancellationToken);

        public ValueTask DisposeAsync() => Db.DisposeAsync();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestUser : ICurrentUser
    {
        public Guid? UserId { get; } = Guid.NewGuid();
        public string? Name => "test";
        public bool IsAuthenticated => true;
        public IReadOnlyCollection<string> Roles { get; set; } = [AppRoles.Admin];
        public bool IsInRole(string role) => Roles.Contains(role);
    }
}
