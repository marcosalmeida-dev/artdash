namespace ArtDash.Domain.Tenants;

/// <summary>Brand identity (owned by <see cref="Tenant"/>).</summary>
public sealed class TenantBranding
{
    public string? DisplayName { get; set; }
    public string? Tagline { get; set; }
    public string? LogoUrl { get; set; }
    public string? LogoDarkUrl { get; set; }
    public string? IconUrl { get; set; }
    public string PrimaryColor { get; set; } = "#2F6FED";
    public string SecondaryColor { get; set; } = "#0F172A";
    public string AccentColor { get; set; } = "#F59E0B";
    public string ConsoleColor { get; set; } = "#111827";
    public string FontFamily { get; set; } = "Inter";
    public int BorderRadius { get; set; } = 10;
    public bool AllowDarkMode { get; set; } = true;
}

/// <summary>Contact data and delivery pricing (owned by <see cref="Tenant"/>).</summary>
public sealed class TenantStoreSettings
{
    public string? Phone { get; set; }
    public string? WhatsApp { get; set; }
    public string? Email { get; set; }

    /// <summary>CNPJ, digits only.</summary>
    public string? Document { get; set; }

    public string? OpeningHours { get; set; }
    public string TimeZoneId { get; set; } = "America/Sao_Paulo";
    public decimal DeliveryFee { get; set; }
    public decimal? FreeDeliveryThreshold { get; set; }
    public decimal? MinimumOrderAmount { get; set; }

    // Delivery calendar and the customer's cancellation deadline (see DeliverySchedule).
    public DeliveryWeekdays DeliveryDays { get; set; } = DeliveryWeekdays.MondayToSaturday;
    public int DeliveryLeadDays { get; set; } = 1;
    public bool CustomerCanCancel { get; set; } = true;
    public int CancelDaysBefore { get; set; } = 1;
    public TimeOnly CancelUntil { get; set; } = new(23, 59);

    /// <summary>The flat delivery fee for an order subtotal, honouring the free-delivery threshold.</summary>
    public decimal DeliveryFeeFor(decimal subtotal) =>
        FreeDeliveryThreshold is > 0 && subtotal >= FreeDeliveryThreshold.Value ? 0m : Math.Max(0m, DeliveryFee);

    public DeliverySchedule Schedule() => new()
    {
        Days = DeliveryDays,
        LeadDays = DeliveryLeadDays,
        CustomerCanCancel = CustomerCanCancel,
        CancelDaysBefore = CancelDaysBefore,
        CancelUntil = CancelUntil
    };
}

/// <summary>
/// Payment configuration (owned by <see cref="Tenant"/>). Mercado Pago secrets are stored already
/// protected (ASP.NET Core Data Protection) — this class never sees them in clear text.
/// </summary>
public sealed class TenantPaymentSettings
{
    public string? MercadoPagoPublicKey { get; set; }
    public string? MercadoPagoAccessTokenProtected { get; set; }
    public string? MercadoPagoWebhookSecretProtected { get; set; }
    public bool MercadoPagoSandbox { get; set; } = true;

    public bool OnlinePixEnabled { get; set; } = true;
    public bool OnlineCreditCardEnabled { get; set; } = true;
    public bool OnlineDebitCardEnabled { get; set; } = true;
    public int MaxInstallments { get; set; } = 1;
    public int PixExpirationMinutes { get; set; } = 30;

    public bool PayOnDeliveryEnabled { get; set; } = true;
    public bool InvoicingEnabled { get; set; }
    public int DefaultPaymentTermDays { get; set; } = 28;

    public bool IsOnlinePaymentConfigured =>
        !string.IsNullOrWhiteSpace(MercadoPagoPublicKey) &&
        !string.IsNullOrWhiteSpace(MercadoPagoAccessTokenProtected) &&
        (OnlinePixEnabled || OnlineCreditCardEnabled || OnlineDebitCardEnabled);

    public bool IsOnlineMethodEnabled(PaymentMethod method) => method switch
    {
        PaymentMethod.Pix => OnlinePixEnabled,
        PaymentMethod.CreditCard => OnlineCreditCardEnabled,
        PaymentMethod.DebitCard => OnlineDebitCardEnabled,
        _ => false
    };
}

/// <summary>
/// Vehicle tracker integration (BMS Rastreamento) (owned by <see cref="Tenant"/>). The password is
/// stored already protected, like the payment secrets.
/// </summary>
public sealed class TenantTrackerSettings
{
    public const int DefaultPollingSeconds = 30;
    public const int DefaultOfflineAfterMinutes = 30;

    public bool Enabled { get; set; }
    public string? Username { get; set; }
    public string? PasswordProtected { get; set; }
    public string? AppId { get; set; }

    /// <summary>Seconds between two reads of the tracker's online queue.</summary>
    public int PollingIntervalSeconds { get; set; } = DefaultPollingSeconds;

    /// <summary>Tracker positions also update the delivery runs in progress of the linked vehicles.</summary>
    public bool FeedDeliveries { get; set; } = true;

    public int OfflineAfterMinutes { get; set; } = DefaultOfflineAfterMinutes;

    public bool IsConfigured =>
        Enabled &&
        !string.IsNullOrWhiteSpace(Username) &&
        !string.IsNullOrWhiteSpace(PasswordProtected);
}

/// <summary>How orders are spread over the vehicles' routes (owned by <see cref="Tenant"/>).</summary>
public sealed class TenantRoutingSettings
{
    /// <summary>New orders go to the vehicle with the nearest route as soon as they are placed.</summary>
    public bool AutoAssignOrders { get; set; } = true;

    /// <summary>
    /// Routes whose distance to the order differs by up to this many km count as a tie, and the tie goes to
    /// the vehicle with fewer orders. Zero: only exactly equal distances tie.
    /// </summary>
    public double TieToleranceKm { get; set; } = Deliveries.RouteAllocator.DefaultTieToleranceKm;
}
