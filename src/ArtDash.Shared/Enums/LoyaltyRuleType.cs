namespace ArtDash.Shared.Enums;

/// <summary>How customers earn points in a loyalty program.</summary>
public enum LoyaltyRuleType
{
    /// <summary>Points for every given amount spent on products (delivery fee left out, discounts taken off).</summary>
    Spending = 1,

    /// <summary>Points for every given quantity bought of the program's products.</summary>
    ProductQuantity = 2
}
