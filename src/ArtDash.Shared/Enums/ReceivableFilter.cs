namespace ArtDash.Shared.Enums;

/// <summary>Filter for the accounts-receivable list (invoiced orders and those delivered without full payment).</summary>
public enum ReceivableFilter
{
    Open = 1,
    Overdue = 2,
    Paid = 3,
    All = 4
}
