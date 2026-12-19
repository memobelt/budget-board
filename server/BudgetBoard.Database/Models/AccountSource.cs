namespace BudgetBoard.Database.Models;

/// <summary>
/// What keeps an account up to date: the user, or a sync provider. Only manual accounts have their
/// balances adjusted when transactions change; providers send their own balances.
/// </summary>
public static class AccountSource
{
    public const string Manual = "Manual";
    public const string SimpleFIN = "SimpleFIN";
    public const string LunchFlow = "LunchFlow";

    private static readonly HashSet<string> _allowedValues = new(
        [Manual, SimpleFIN, LunchFlow],
        StringComparer.Ordinal
    );
    public static IReadOnlyCollection<string> AllowedValues => _allowedValues;

    public static bool IsValid(string source)
    {
        return _allowedValues.Contains(source);
    }
}
