using ArtDash.Application.Common.Exceptions;
using ArtDash.Application.Common.Interfaces;
using ArtDash.Application.Features.Orders;
using ArtDash.Domain.Catalog;
using ArtDash.Domain.Common;
using ArtDash.Domain.Customers;
using ArtDash.Domain.Deliveries;
using ArtDash.Domain.Orders;
using ArtDash.Domain.Tenants;
using ArtDash.Infrastructure.MultiTenancy;
using ArtDash.Infrastructure.Persistence;
using ArtDash.Infrastructure.Persistence.Interceptors;
using ArtDash.Shared.Constants;
using ArtDash.Shared.Contracts.Common;
using ArtDash.Shared.Contracts.Orders;
using ArtDash.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace ArtDash.Infrastructure.Tests;

/// <summary>
/// The order flow through the handlers and EF Core (in memory): deliveries recorded by staff (on and off a run),
/// the customer's cancellation deadline, retroactive orders and what ends up in accounts receivable.
/// </summary>
public sealed class OrderFlowTests
{
    // Wednesday 2026-12-02, 12:00 in São Paulo (UTC-3).
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = new(2026, 12, 2);

    private readonly TimeProvider _clock = new FixedClock(Now);
    private readonly CurrentTenant _tenant = new();
    private readonly DbContextOptions<ApplicationDbContext> _options;

    public OrderFlowTests()
    {
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableEntityInterceptor(Staff, _tenant, _clock))
            .Options;
    }

    private static readonly TestUser Staff = new(null, "Gerente", AppRoles.Manager);

    private ApplicationDbContext Db() => new(_options, _tenant);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // ------------------------------------------------------------ delivery recorded by staff

    [Fact]
    public async Task Staff_delivering_an_order_on_the_road_closes_its_stop_the_run_and_the_payment()
    {
        var seed = await SeedAsync();
        Guid runId;
        await using (var db = Db())
        {
            var order = await db.Orders.SingleAsync(o => o.Id == seed.OnDelivery, Token);
            var run = await RunAsync(db, [order.Id]);
            run.Start(Now.UtcDateTime.AddHours(-2));
            order.MarkOutForDelivery(run.Id, Now.UtcDateTime.AddHours(-2), "Carlos");
            db.Deliveries.Add(run);
            await db.SaveChangesAsync(Token);
            runId = run.Id;
        }

        await using (var db = Db())
        {
            await new MarkOrderDeliveredCommandHandler(db, Staff, _tenant, _clock).Handle(new MarkOrderDeliveredCommand(seed.OnDelivery,
                new MarkOrderDeliveredRequest
                {
                    DeliveredAt = new DateTime(2026, 12, 2, 11, 30, 0),
                    RecipientName = "Ana",
                    CollectedAmount = 500m,
                    CollectedMethod = PaymentMethod.Cash
                }), Token);
        }

        await using var check = Db();
        var delivered = await check.Orders.Include(o => o.Payments).SingleAsync(o => o.Id == seed.OnDelivery, Token);
        delivered.Status.ShouldBe(OrderStatus.Delivered);
        delivered.DeliveredAt.ShouldBe(new DateTime(2026, 12, 2, 14, 30, 0, DateTimeKind.Utc));
        delivered.PaymentStatus.ShouldBe(PaymentStatus.Paid);
        delivered.Payments.Single().Amount.ShouldBe(delivered.Total);

        var closed = await check.Deliveries.Include(d => d.Stops).SingleAsync(d => d.Id == runId, Token);
        closed.Status.ShouldBe(DeliveryStatus.Completed);
        closed.Stops.Single().Status.ShouldBe(DeliveryStopStatus.Delivered);
        closed.Stops.Single().RecipientName.ShouldBe("Ana");
    }

    [Fact]
    public async Task Delivering_or_cancelling_an_order_on_a_planned_run_takes_it_off_and_an_empty_run_is_cancelled()
    {
        var seed = await SeedAsync();
        Guid runId;
        await using (var db = Db())
        {
            var orders = await db.Orders.Where(o => o.Id == seed.OnDelivery || o.Id == seed.Invoiced).ToListAsync(Token);
            var run = await RunAsync(db, [seed.OnDelivery, seed.Invoiced]);
            orders.ForEach(o => o.AssignToDelivery(run.Id, seed.Van));
            db.Deliveries.Add(run);
            await db.SaveChangesAsync(Token);
            runId = run.Id;
        }

        await using (var db = Db())
        {
            await new MarkOrderDeliveredCommandHandler(db, Staff, _tenant, _clock)
                .Handle(new MarkOrderDeliveredCommand(seed.OnDelivery, new MarkOrderDeliveredRequest()), Token);
        }

        await using (var check = Db())
        {
            var run = await check.Deliveries.Include(d => d.Stops).SingleAsync(d => d.Id == runId, Token);
            run.Status.ShouldBe(DeliveryStatus.Planned);
            run.Stops.Single().OrderId.ShouldBe(seed.Invoiced);
            run.Stops.Single().Sequence.ShouldBe(1);

            var delivered = await check.Orders.SingleAsync(o => o.Id == seed.OnDelivery, Token);
            delivered.Status.ShouldBe(OrderStatus.Delivered);
            delivered.DeliveryId.ShouldBeNull();
            delivered.PaymentStatus.ShouldBe(PaymentStatus.Pending);
        }

        await using (var db = Db())
        {
            await new CancelOrderCommandHandler(db, Staff, _clock).Handle(new CancelOrderCommand(seed.Invoiced, "Cliente desistiu"), Token);
        }

        await using var final = Db();
        (await final.Deliveries.SingleAsync(d => d.Id == runId, Token)).Status.ShouldBe(DeliveryStatus.Cancelled);
        (await final.Orders.SingleAsync(o => o.Id == seed.Invoiced, Token)).Status.ShouldBe(OrderStatus.Cancelled);
    }

    // ------------------------------------------------------------ customer cancellation

    [Fact]
    public async Task The_customer_cancels_until_the_day_before_the_delivery()
    {
        var seed = await SeedAsync();
        var customer = new TestUser(seed.CustomerUserId, "Mercadinho", AppRoles.Customer);

        // Delivery tomorrow: the deadline is today at 23:59.
        await using (var db = Db())
        {
            await new CancelMyOrderCommandHandler(db, customer, _tenant, _clock).Handle(new CancelMyOrderCommand(seed.OnDelivery), Token);
        }

        // Delivery today: the deadline was yesterday.
        await using (var db = Db())
        {
            var order = await db.Orders.SingleAsync(o => o.Id == seed.Invoiced, Token);
            order.ScheduleFor(Today);
            await db.SaveChangesAsync(Token);
        }

        await using (var db = Db())
        {
            var refused = await Should.ThrowAsync<DomainException>(() =>
                new CancelMyOrderCommandHandler(db, customer, _tenant, _clock).Handle(new CancelMyOrderCommand(seed.Invoiced), Token));
            refused.Message.ShouldContain("01/12");
        }

        await using var check = Db();
        (await check.Orders.SingleAsync(o => o.Id == seed.OnDelivery, Token)).Status.ShouldBe(OrderStatus.Cancelled);
        (await check.Orders.SingleAsync(o => o.Id == seed.Invoiced, Token)).Status.ShouldBe(OrderStatus.Confirmed);
    }

    [Fact]
    public async Task The_customer_order_page_says_until_when_it_can_be_cancelled()
    {
        var seed = await SeedAsync();
        var customer = new TestUser(seed.CustomerUserId, "Mercadinho", AppRoles.Customer);

        await using var db = Db();
        var dto = await new GetMyOrderQueryHandler(db, customer, _tenant, _clock).Handle(new GetMyOrderQuery(seed.OnDelivery), Token);

        dto.ScheduledDate.ShouldBe(Today.AddDays(1));
        dto.CustomerCanCancel.ShouldBeTrue();

        // Today at 23:59 (São Paulo), up to the end of that minute.
        dto.CustomerCancelDeadline!.Value.ShouldBeInRange(
            new DateTime(2026, 12, 3, 2, 59, 59, DateTimeKind.Utc), new DateTime(2026, 12, 3, 3, 0, 0, DateTimeKind.Utc));
    }

    // ------------------------------------------------------------ placing orders

    [Fact]
    public async Task The_storefront_only_accepts_the_store_delivery_days()
    {
        var seed = await SeedAsync();
        var customer = new TestUser(seed.CustomerUserId, "Mercadinho", AppRoles.Customer);

        // Sunday is not a delivery day (Monday to Saturday).
        await using (var db = Db())
        {
            await Should.ThrowAsync<RequestValidationException>(() => Place(db, customer, OrderChannel.Storefront, seed, new DateOnly(2026, 12, 6)));
        }

        // Without a date: the first available one (tomorrow).
        await using (var db = Db())
        {
            var placed = await Place(db, customer, OrderChannel.Storefront, seed, date: null);
            var order = await db.Orders.SingleAsync(o => o.Id == placed.OrderId, Token);
            order.ScheduledDate.ShouldBe(Today.AddDays(1));
            order.Status.ShouldBe(OrderStatus.Pending);
        }
    }

    [Fact]
    public async Task A_retroactive_order_is_delivered_in_the_past_with_the_price_charged_then_and_stays_open()
    {
        var seed = await SeedAsync();

        PlaceOrderResultDto placed;
        await using (var db = Db())
        {
            placed = await Place(db, Staff, OrderChannel.Backoffice, seed, date: null, retroactive: new RetroactiveOrderRequest
            {
                DeliveredAt = new DateTime(2026, 11, 20, 10, 0, 0),
                RecipientName = "João",
                VehicleId = seed.Van
            }, unitPrice: 9.5m, includeDiscontinued: true);
        }

        await using var check = Db();
        var order = await check.Orders.Include(o => o.Items).Include(o => o.StatusHistory).SingleAsync(o => o.Id == placed.OrderId, Token);
        order.IsRetroactive.ShouldBeTrue();
        order.Status.ShouldBe(OrderStatus.Delivered);
        order.PlacedAt.ShouldBe(new DateTime(2026, 11, 20, 13, 0, 0, DateTimeKind.Utc));
        order.DeliveredAt.ShouldBe(order.PlacedAt);
        order.ScheduledDate.ShouldBe(new DateOnly(2026, 11, 20));
        order.Items.ShouldAllBe(i => i.UnitPrice == 9.5m);
        order.Items.Count.ShouldBe(2);
        order.VehicleId.ShouldBe(seed.Van);
        order.DeliveryId.ShouldBeNull();
        order.PaymentStatus.ShouldBe(PaymentStatus.Pending);
        order.StatusHistory.Last().Note.ShouldBe("Pedido retroativo · recebido por João");

        // Open receivables: the invoice from the seed and this order, delivered without payment.
        var receivables = await new GetReceivablesQueryHandler(check, _tenant, _clock).Handle(new GetReceivablesQuery(new ReceivableQuery()), Token);
        var open = receivables.Page.Items.Single(r => r.OrderId == order.Id);
        open.PaymentTiming.ShouldBe(PaymentTiming.OnDelivery);
        open.DueDate.ShouldBeNull();
        open.DeliveredAt.ShouldBe(order.DeliveredAt);
        receivables.Page.Items.Count.ShouldBe(2);
        receivables.TotalOpen.ShouldBe(order.Total + 60m);
    }

    [Fact]
    public async Task A_retroactive_invoice_ignores_the_credit_limit_and_falls_due_from_the_delivery()
    {
        var seed = await SeedAsync(creditLimit: 1m);

        await using var db = Db();
        var placed = await Place(db, Staff, OrderChannel.Backoffice, seed, date: null, timing: PaymentTiming.Invoiced,
            retroactive: new RetroactiveOrderRequest { DeliveredAt = new DateTime(2026, 11, 20, 10, 0, 0) });

        var order = await db.Orders.SingleAsync(o => o.Id == placed.OrderId, Token);
        order.DueDate.ShouldBe(new DateOnly(2026, 11, 20).AddDays(28));
        order.Status.ShouldBe(OrderStatus.Delivered);
    }

    [Fact]
    public async Task A_retroactive_order_already_paid_is_not_a_receivable_and_cannot_be_in_the_future()
    {
        var seed = await SeedAsync();

        await using (var db = Db())
        {
            var placed = await Place(db, Staff, OrderChannel.Backoffice, seed, date: null, retroactive: new RetroactiveOrderRequest
            {
                DeliveredAt = new DateTime(2026, 11, 25, 9, 0, 0),
                Payment = new RetroactivePaymentRequest { Method = PaymentMethod.Pix }
            });

            var order = await db.Orders.SingleAsync(o => o.Id == placed.OrderId, Token);
            order.PaymentStatus.ShouldBe(PaymentStatus.Paid);
            order.PaidAt.ShouldBe(order.DeliveredAt);

            var receivables = await new GetReceivablesQueryHandler(db, _tenant, _clock)
                .Handle(new GetReceivablesQuery(new ReceivableQuery { Filter = ReceivableFilter.All }), Token);
            receivables.Page.Items.ShouldNotContain(r => r.OrderId == placed.OrderId);
        }

        await using (var db = Db())
        {
            await Should.ThrowAsync<RequestValidationException>(() => Place(db, Staff, OrderChannel.Backoffice, seed, date: null,
                retroactive: new RetroactiveOrderRequest { DeliveredAt = new DateTime(2026, 12, 2, 13, 0, 0) }));
        }
    }

    // ------------------------------------------------------------ helpers

    private sealed record Seeded(Guid CustomerId, Guid CustomerUserId, Guid Product, Guid Discontinued, Guid Van, Guid OnDelivery, Guid Invoiced);

    /// <summary>
    /// A store delivering Monday to Saturday (cancel until 23:59 the day before), a customer with an account, two
    /// products (one discontinued), a van with its driver and two confirmed orders for tomorrow.
    /// </summary>
    private async Task<Seeded> SeedAsync(decimal? creditLimit = null)
    {
        var tenant = new Tenant("Distribuidora", "dist");
        tenant.Store.TimeZoneId = "America/Sao_Paulo";
        tenant.Payments.InvoicingEnabled = true;
        _tenant.Set(tenant.Id, tenant.Slug);

        var customer = new Customer
        {
            Name = "Mercadinho",
            UserId = Guid.NewGuid(),
            Address = Address(),
            AllowInvoicing = true,
            PaymentTermDays = 28,
            CreditLimit = creditLimit
        };
        var product = new Product { Name = "Água 20 L", Price = 12m, Unit = UnitOfMeasure.Unit };
        var discontinued = new Product { Name = "Copo 200 ml", Price = 8m, Unit = UnitOfMeasure.Unit, IsActive = false };
        var driver = new Driver { UserId = Guid.NewGuid(), Name = "Carlos" };
        var van = new Vehicle { Plate = "ABC1D23", Type = VehicleType.Van };

        var placedAt = Now.UtcDateTime.AddHours(-3);
        var onDelivery = ConfirmedOrder("000001", customer, product, PaymentTiming.OnDelivery, placedAt);
        var invoiced = ConfirmedOrder("000002", customer, product, PaymentTiming.Invoiced, placedAt);

        await using var db = Db();
        db.Tenants.Add(tenant);
        db.Customers.Add(customer);
        db.Products.AddRange(product, discontinued);
        db.Drivers.Add(driver);
        db.Vehicles.Add(van);
        db.Orders.AddRange(onDelivery, invoiced);
        await db.SaveChangesAsync(Token);

        return new Seeded(customer.Id, customer.UserId!.Value, product.Id, discontinued.Id, van.Id, onDelivery.Id, invoiced.Id);
    }

    private static Order ConfirmedOrder(string number, Customer customer, Product product, PaymentTiming timing, DateTime placedAt)
    {
        var order = Order.Create(number, number + "TRACK", customer, OrderChannel.Backoffice, timing, PaymentMethod.Cash,
            customer.Address, null, placedAt, "Gerente");
        order.AddItem(product.Id, product.Name, null, product.Unit, product.Price, 5);
        if (timing == PaymentTiming.Invoiced)
        {
            order.SetDueDate(Today.AddDays(28));
        }

        order.ScheduleFor(Today.AddDays(1));
        order.EnsureReadyToPlace();
        order.Confirm(placedAt, "Gerente");
        return order;
    }

    private static async Task<Delivery> RunAsync(ApplicationDbContext db, IReadOnlyList<Guid> orderIds) =>
        Delivery.Plan("E00001", await db.Drivers.SingleAsync(Token), await db.Vehicles.SingleAsync(Token), Now.UtcDateTime, orderIds, null);

    private Task<PlaceOrderResultDto> Place(
        ApplicationDbContext db, ICurrentUser user, OrderChannel channel, Seeded seed, DateOnly? date,
        RetroactiveOrderRequest? retroactive = null, decimal? unitPrice = null, bool includeDiscontinued = false,
        PaymentTiming timing = PaymentTiming.OnDelivery)
    {
        var items = new List<OrderItemRequest> { new() { ProductId = seed.Product, Quantity = 2, UnitPrice = unitPrice } };
        if (includeDiscontinued)
        {
            items.Add(new OrderItemRequest { ProductId = seed.Discontinued, Quantity = 1, UnitPrice = unitPrice });
        }

        var request = new PlaceOrderRequest
        {
            CustomerId = channel == OrderChannel.Backoffice ? seed.CustomerId : null,
            Items = items,
            DeliveryAddress = new AddressDto
            {
                ZipCode = "88160000",
                Street = "Rua das Flores",
                Number = "10",
                District = "Centro",
                City = "Biguaçu",
                State = "SC"
            },
            PaymentTiming = timing,
            PaymentMethod = PaymentMethod.Cash,
            ScheduledDate = date,
            Retroactive = retroactive
        };

        return new PlaceOrderCommandHandler(db, _tenant, user, new Sequences(), _clock)
            .Handle(new PlaceOrderCommand(request, channel), Token);
    }

    private static Address Address() => new()
    {
        ZipCode = "88160000",
        Street = "Rua das Flores",
        Number = "10",
        District = "Centro",
        City = "Biguaçu",
        State = "SC"
    };

    private sealed class Sequences : ISequenceGenerator
    {
        private long _next = 100;

        public Task<long> NextAsync(string sequenceName, CancellationToken cancellationToken) => Task.FromResult(_next++);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class TestUser(Guid? userId, string name, params string[] roles) : ICurrentUser
    {
        public Guid? UserId => userId;
        public string? Name => name;
        public bool IsAuthenticated => true;
        public IReadOnlyCollection<string> Roles => roles;
        public bool IsInRole(string role) => roles.Contains(role);
    }
}
