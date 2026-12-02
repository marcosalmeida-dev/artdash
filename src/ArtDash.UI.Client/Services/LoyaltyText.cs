namespace ArtDash.UI.Client.Services;

/// <summary>
/// How loyalty programs are described on every screen: "1 ponto a cada R$ 10,00 em compras", "01/12/2026 a
/// 31/12/2026", the status colours.
/// </summary>
public static class LoyaltyText
{
    /// <summary>"1 ponto", "1.250 pontos".</summary>
    public static string Points(IStringLocalizer localizer, int points) =>
        Math.Abs(points) == 1
            ? localizer["Loyalty.PointsOne", Fmt.Number(points, 0)]
            : localizer["Loyalty.PointsMany", Fmt.Number(points, 0)];

    /// <summary>"+50 pontos" / "−20 pontos" (manual entries).</summary>
    public static string SignedPoints(IStringLocalizer localizer, int points) =>
        (points > 0 ? "+" : points < 0 ? "−" : string.Empty) + Points(localizer, Math.Abs(points));

    /// <summary>An amount of the rule's unit: "R$ 10,00" (spending) or "6" (quantity).</summary>
    public static string Amount(LoyaltyRuleType rule, decimal value) =>
        rule == LoyaltyRuleType.Spending ? Fmt.Money(value) : Fmt.Quantity(value);

    /// <summary>The rule in one line: "1 ponto a cada R$ 10,00 em compras".</summary>
    public static string Rule(IStringLocalizer localizer, LoyaltyRuleType rule, decimal step, int pointsPerStep) =>
        rule == LoyaltyRuleType.Spending
            ? localizer["Loyalty.RuleSpending", Points(localizer, pointsPerStep), Fmt.Money(step)]
            : localizer["Loyalty.RuleQuantity", Points(localizer, pointsPerStep), Fmt.Quantity(step)];

    /// <summary>"01/12/2026 a 31/12/2026" or "A partir de 01/12/2026".</summary>
    public static string Window(IStringLocalizer localizer, DateOnly startsOn, DateOnly? endsOn) =>
        endsOn is { } end
            ? localizer["Loyalty.WindowRange", Fmt.Date(startsOn), Fmt.Date(end)]
            : localizer["Loyalty.WindowOpen", Fmt.Date(startsOn)];

    public static Color StatusColor(LoyaltyProgramStatus status) => status switch
    {
        LoyaltyProgramStatus.Active => Color.Success,
        LoyaltyProgramStatus.Scheduled => Color.Info,
        LoyaltyProgramStatus.Paused => Color.Warning,
        _ => Color.Default
    };

    public static string StatusIcon(LoyaltyProgramStatus status) => status switch
    {
        LoyaltyProgramStatus.Active => Icons.Material.Rounded.PlayCircle,
        LoyaltyProgramStatus.Scheduled => Icons.Material.Rounded.Schedule,
        LoyaltyProgramStatus.Paused => Icons.Material.Rounded.PauseCircle,
        _ => Icons.Material.Rounded.EventBusy
    };

    /// <summary>Progress towards the next points, 0–100.</summary>
    public static double NextPointsPercent(decimal step, decimal remaining) =>
        step <= 0 ? 0 : Math.Clamp((double)((step - remaining) / step) * 100, 0, 100);

    /// <summary>Progress towards the reward goal, 0–100.</summary>
    public static double RewardPercent(int points, int? goal) =>
        goal is > 0 ? Math.Clamp(points * 100d / goal.Value, 0, 100) : 0;
}
